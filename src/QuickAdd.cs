using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Servix;

/// <summary>Una versión descargable de un paquete.</summary>
public sealed record PkgVersion(string Label, string Url, string Folder, string? Sha256 = null);

/// <summary>Un programa que se puede descargar e instalar desde Servix (Quick add).</summary>
public sealed class Package
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    /// <summary>Texto en español; la ventana lo traduce con L.T.</summary>
    public required string Description { get; init; }
    public required string Group { get; init; }
    public required Func<Task<List<PkgVersion>>> Fetch { get; init; }
    /// <summary>Carpeta final donde queda instalada la versión.</summary>
    public required Func<Config, PkgVersion, string> Target { get; init; }
    /// <summary>Versiones ya instaladas (para mostrarlas en la ventana).</summary>
    public required Func<Config, string[]> Installed { get; init; }
    /// <summary>Dentro de lo descomprimido, la carpeta que contiene el programa.</summary>
    public Func<string, string> Root { get; init; } = QuickAdd.SingleFolder;
    /// <summary>La descarga no es un zip sino el archivo final (composer.phar, adminer).</summary>
    public string? FileName { get; init; }
    /// <summary>Reemplaza lo instalado en vez de crear otra carpeta (Composer, phpMyAdmin, Adminer).</summary>
    public bool Replaces { get; init; }
    /// <summary>Archivos que se conservan al reemplazar (por ejemplo la configuración de phpMyAdmin).</summary>
    public string[] Keep { get; init; } = [];
    public Func<Config, string, Action<string>, Task>? After { get; init; }
    /// <summary>Crea un sitio en www: hay que recargar los sitios al terminar.</summary>
    public bool IsSite { get; init; }

    public bool IsInstalled(Config c, PkgVersion v) => !Replaces && Directory.Exists(Target(c, v));
}

public static class QuickAdd
{
    /// <summary>Lo básico que se descarga en el primer arranque.</summary>
    public static readonly string[] Essentials = ["apache", "php", "mysql", "mailpit", "composer"];

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var h = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromMinutes(30),
        };
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"Servix/{L.Version}");
        return h;
    }

    // ───────────────────────────── Catálogo ─────────────────────────────
    public static readonly Package[] Catalog =
    [
        new()
        {
            Id = "php", Name = "PHP", Group = "Lenguajes",
            Description = "Versiones thread-safe de windows.php.net (sirven para Apache y Nginx).",
            Fetch = FetchPhp, Target = (c, v) => Bin(c, "php", v.Folder), Installed = c => Numbers(c, "php"),
            After = (c, dir, log) =>
            {
                if (ApacheService.EnsurePhpIni(c, dir) is string m) log(m);
                return Task.CompletedTask;
            },
        },
        new()
        {
            Id = "node", Name = "Node.js", Group = "Lenguajes",
            Description = "Node.js con npm, de nodejs.org.",
            Fetch = FetchNode, Target = (c, v) => Bin(c, "nodejs", v.Folder), Installed = c => Numbers(c, "nodejs"),
        },
        new()
        {
            Id = "python", Name = "Python", Group = "Lenguajes",
            Description = "Python completo (con pip), del paquete oficial de python.org en NuGet.",
            Fetch = FetchPython, Target = (c, v) => Bin(c, "python", v.Folder), Installed = c => Numbers(c, "python"),
            Root = dir => Path.Combine(dir, "tools"),
            After = async (_, dir, log) =>
            {
                log(L.T("Python: instalando pip..."));
                var (code, _) = await Task.Run(() => Proc.Run(Path.Combine(dir, "python.exe"), "-m ensurepip --default-pip", timeoutMs: 180000));
                log(code == 0 ? L.T("Python: pip listo.") : L.T("Python: no se pudo instalar pip (Python funciona igual)."));
            },
        },
        new()
        {
            Id = "ruby", Name = "Ruby", Group = "Lenguajes",
            Description = "RubyInstaller (sin DevKit). Para gemas con código nativo, ejecuta \"ridk install\" en la terminal.",
            Fetch = FetchRuby, Target = (c, v) => Bin(c, "ruby", v.Folder), Installed = c => Numbers(c, "ruby"),
        },
        new()
        {
            Id = "go", Name = "Go", Group = "Lenguajes",
            Description = "Go de go.dev (go, gofmt).",
            Fetch = FetchGo, Target = (c, v) => Bin(c, "go", v.Folder), Installed = c => Numbers(c, "go"),
        },
        new()
        {
            Id = "composer", Name = "Composer", Group = "Lenguajes",
            Description = "Gestor de paquetes de PHP. Se reemplaza por la última versión estable.",
            Fetch = FetchComposer, Replaces = true, FileName = "composer.phar",
            Target = (c, _) => Path.Combine(c.BinRoot, "composer"),
            Installed = c => File.Exists(Path.Combine(c.BinRoot, "composer", "composer.phar")) ? [L.T("instalado")] : [],
            After = (_, dir, _) =>
            {
                var bat = Path.Combine(dir, "composer.bat");
                if (!File.Exists(bat)) File.WriteAllText(bat, "@php \"%~dp0composer.phar\" %*\r\n");
                return Task.CompletedTask;
            },
        },
        new()
        {
            Id = "apache", Name = "Apache", Group = "Servidores",
            Description = "Compilaciones de Apache Lounge para Windows (64 bits).",
            Fetch = FetchApache, Target = (c, v) => Bin(c, "apache", v.Folder), Installed = c => Numbers(c, "apache"),
            Root = dir => Directory.GetDirectories(dir, "Apache24", SearchOption.AllDirectories).FirstOrDefault() ?? SingleFolder(dir),
        },
        new()
        {
            Id = "nginx", Name = "Nginx", Group = "Servidores",
            Description = "Versiones mainline y estable de nginx.org.",
            Fetch = FetchNginx, Target = (c, v) => Bin(c, "nginx", v.Folder), Installed = c => Numbers(c, "nginx"),
        },
        new()
        {
            Id = "mysql", Name = "MySQL", Group = "Servidores",
            Description = "MySQL Community (zip oficial, ~300 MB). Pasar de 8.4 a 9.x actualiza tus datos y no se puede volver atrás.",
            Fetch = FetchMySql, Target = (c, v) => Bin(c, "mysql", v.Folder), Installed = c => Numbers(c, "mysql"),
        },
        new()
        {
            Id = "mailpit", Name = "Mailpit", Group = "Servidores",
            Description = "Atrapa los correos de PHP. Servix usa siempre la versión más nueva instalada.",
            Fetch = () => FetchGitHub("Mailpit", "axllent/mailpit", "mailpit-windows-amd64.zip", tag => tag.TrimStart('v')),
            Target = (c, v) => Bin(c, "mailpit", v.Folder), Installed = c => Numbers(c, "mailpit"),
        },
        new()
        {
            Id = "redis", Name = "Redis", Group = "Servidores",
            Description = "Redis para Windows (tporadowski/redis).",
            Fetch = () => FetchGitHub("Redis", "tporadowski/redis", @"Redis-x64-[\d.]+\.zip", tag => "redis-" + tag.TrimStart('v')),
            Target = (c, v) => Bin(c, "redis", v.Folder), Installed = c => Numbers(c, "redis"),
        },
        new()
        {
            Id = "mariadb", Name = "MariaDB", Group = "Bases de datos",
            Description = "Alternativa a MySQL (puerto 3307 por defecto). Actívala en Preferencias → Servicios.",
            Fetch = FetchMariaDb, Target = (c, v) => Bin(c, "mariadb", v.Folder), Installed = c => Numbers(c, "mariadb"),
        },
        new()
        {
            Id = "postgresql", Name = "PostgreSQL", Group = "Bases de datos",
            Description = "Binarios oficiales de EDB (~330 MB). Puerto 5433 por defecto. Actívalo en Preferencias → Servicios.",
            Fetch = FetchPostgres, Target = (c, v) => Bin(c, "postgresql", v.Folder), Installed = c => Numbers(c, "postgresql"),
        },
        new()
        {
            Id = "mongodb", Name = "MongoDB", Group = "Bases de datos",
            Description = "MongoDB Community Server. Actívalo en Preferencias → Servicios.",
            Fetch = FetchMongo, Target = (c, v) => Bin(c, "mongodb", v.Folder), Installed = c => Numbers(c, "mongodb"),
        },
        new()
        {
            Id = "cloudflared", Name = "Cloudflare Tunnel", Group = "Compartir",
            Description = "Comparte tus sitios en internet sin crear cuenta (Menú → www → Compartir).",
            Fetch = () => FetchGitHub("cloudflared", "cloudflare/cloudflared", @"cloudflared-windows-amd64\.exe", _ => "cloudflared"),
            Replaces = true, FileName = "cloudflared.exe",
            Target = (c, _) => Path.Combine(c.BinRoot, "cloudflared"),
            Installed = c => File.Exists(Path.Combine(c.BinRoot, "cloudflared", "cloudflared.exe")) ? [L.T("instalado")] : [],
        },
        new()
        {
            Id = "ngrok", Name = "ngrok", Group = "Compartir",
            Description = "Otra forma de compartir sitios; necesita una cuenta gratis de ngrok.",
            Fetch = () => Task.FromResult(new List<PkgVersion>
                { new(L.T("ngrok v3 (estable)"), "https://bin.equinox.io/c/bNyj1mQVY4c/ngrok-v3-stable-windows-amd64.zip", "ngrok") }),
            Replaces = true,
            Target = (c, _) => Path.Combine(c.BinRoot, "ngrok"),
            Installed = c => File.Exists(Path.Combine(c.BinRoot, "ngrok", "ngrok.exe")) ? [L.T("instalado")] : [],
        },
        new()
        {
            Id = "phpmyadmin", Name = "phpMyAdmin", Group = "Bases de datos",
            Description = "Administrador web de MySQL. Queda en http://{0} (la 6.0 es para PHP 8.4 o más nuevo).",
            Fetch = FetchPhpMyAdmin, Replaces = true, IsSite = true, Keep = ["config.inc.php"],
            Target = (c, _) => Path.Combine(c.WwwRoot, "phpmyadmin"),
            Installed = c => Directory.Exists(Path.Combine(c.WwwRoot, "phpmyadmin")) ? [L.T("instalado")] : [],
            After = (c, dir, _) => { WritePhpMyAdminConfig(c, dir); return Task.CompletedTask; },
        },
        new()
        {
            Id = "adminer", Name = "Adminer", Group = "Bases de datos",
            Description = "Administrador de bases de datos en un solo archivo. Queda en http://{0}",
            Fetch = () => Task.FromResult(new List<PkgVersion> { new(L.T("Adminer (última versión)"), "https://www.adminer.org/latest.php", "adminer") }),
            Replaces = true, IsSite = true, FileName = "index.php",
            Target = (c, _) => Path.Combine(c.WwwRoot, "adminer"),
            Installed = c => File.Exists(Path.Combine(c.WwwRoot, "adminer", "index.php")) ? [L.T("instalado")] : [],
        },
    ];

    private static string Bin(Config c, string kind, string folder) => Path.Combine(c.BinRoot, kind, folder);
    private static string[] Numbers(Config c, string kind) => Versions.List(c.BinRoot, kind).Select(Versions.Number).ToArray();

    // ───────────────────────────── Fuentes de versiones ─────────────────────────────
    private static async Task<JsonDocument> Json(string url) => JsonDocument.Parse(await Http.GetStringAsync(url));

    private static async Task<List<PkgVersion>> FetchPhp()
    {
        const string baseUrl = "https://downloads.php.net/~windows/releases/";
        using var doc = await Json(baseUrl + "releases.json");
        var list = new List<(System.Version V, PkgVersion P)>();
        foreach (var minor in doc.RootElement.EnumerateObject())
        {
            var version = minor.Value.GetProperty("version").GetString()!;
            var ts = minor.Value.EnumerateObject()
                .FirstOrDefault(p => p.Name.StartsWith("ts-") && p.Name.EndsWith("-x64") && p.Value.TryGetProperty("zip", out _));
            if (ts.Value.ValueKind != JsonValueKind.Object) continue;
            var zip = ts.Value.GetProperty("zip");
            var path = zip.GetProperty("path").GetString()!;
            var sha = zip.TryGetProperty("sha256", out var s) ? s.GetString() : null;
            list.Add((System.Version.Parse(version), new PkgVersion($"PHP {version}", baseUrl + path, Path.GetFileNameWithoutExtension(path), sha)));
        }
        return list.OrderByDescending(x => x.V).Select(x => x.P).ToList();
    }

    private static async Task<List<PkgVersion>> FetchNode()
    {
        using var doc = await Json("https://nodejs.org/dist/index.json");
        var result = new List<PkgVersion>();
        var majors = new HashSet<string>();
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            var v = r.GetProperty("version").GetString()!;
            if (!Regex.IsMatch(v, @"^v\d+\.\d+\.\d+$")) continue;
            if (!r.GetProperty("files").EnumerateArray().Any(f => f.GetString() == "win-x64-zip")) continue;
            var major = v.Split('.')[0];
            if (!majors.Add(major)) continue;
            var lts = r.GetProperty("lts");
            bool isLts = lts.ValueKind == JsonValueKind.String;
            // La versión actual más nueva y las LTS (las recomendadas para proyectos).
            if (result.Count > 0 && !isLts) continue;
            var name = $"node-{v}-win-x64";
            result.Add(new PkgVersion($"Node.js {v.TrimStart('v')}" + (isLts ? $" (LTS {lts.GetString()})" : ""),
                $"https://nodejs.org/dist/{v}/{name}.zip", name));
            if (result.Count >= 5) break;
        }
        return result;
    }

    private static async Task<List<PkgVersion>> FetchPython()
    {
        using var doc = await Json("https://api.nuget.org/v3-flatcontainer/python/index.json");
        return doc.RootElement.GetProperty("versions").EnumerateArray()
            .Select(e => e.GetString()!)
            .Where(v => Regex.IsMatch(v, @"^3\.\d+\.\d+$"))
            .Select(System.Version.Parse)
            .GroupBy(v => (v.Major, v.Minor))
            .Select(g => g.Max()!)
            .OrderByDescending(v => v)
            .Take(5)
            .Select(v => new PkgVersion($"Python {v}", $"https://api.nuget.org/v3-flatcontainer/python/{v}/python.{v}.nupkg", $"python-{v}"))
            .ToList();
    }

    private static async Task<List<PkgVersion>> FetchGo()
    {
        using var doc = await Json("https://go.dev/dl/?mode=json&include=all");
        var result = new List<PkgVersion>();
        var minors = new HashSet<string>();
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            if (!r.GetProperty("stable").GetBoolean()) continue;
            var version = r.GetProperty("version").GetString()!.TrimStart('g', 'o');   // "go1.27.4" -> "1.27.4"
            if (!minors.Add(string.Join('.', version.Split('.').Take(2)))) continue;   // la última de cada rama
            var file = r.GetProperty("files").EnumerateArray().FirstOrDefault(f =>
                f.GetProperty("os").GetString() == "windows" && f.GetProperty("arch").GetString() == "amd64" &&
                f.GetProperty("kind").GetString() == "archive");
            if (file.ValueKind != JsonValueKind.Object) continue;
            var name = file.GetProperty("filename").GetString()!;
            result.Add(new PkgVersion($"Go {version}", "https://go.dev/dl/" + name, $"go-{version}",
                file.TryGetProperty("sha256", out var sha) ? sha.GetString() : null));
            if (result.Count >= 3) break;
        }
        return result;
    }

    private static async Task<List<PkgVersion>> FetchRuby()
    {
        using var doc = await Json("https://api.github.com/repos/oneclick/rubyinstaller2/releases?per_page=30");
        var result = new List<PkgVersion>();
        var minors = new HashSet<string>();
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            if (r.GetProperty("prerelease").GetBoolean()) continue;
            foreach (var a in r.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString()!;
                var m = System.Text.RegularExpressions.Regex.Match(name, @"^rubyinstaller-(\d+\.\d+)\.(\d+)-\d+-x64\.7z$");
                if (!m.Success || !minors.Add(m.Groups[1].Value)) continue;
                var version = $"{m.Groups[1].Value}.{m.Groups[2].Value}";
                result.Add(new PkgVersion($"Ruby {version}", a.GetProperty("browser_download_url").GetString()!, $"ruby-{version}"));
            }
            if (result.Count >= 3) break;
        }
        return result;
    }

    private static async Task<List<PkgVersion>> FetchComposer()
    {
        using var doc = await Json("https://getcomposer.org/versions");
        var stable = doc.RootElement.GetProperty("stable")[0];
        var version = stable.GetProperty("version").GetString();
        return [new PkgVersion($"Composer {version}", "https://getcomposer.org" + stable.GetProperty("path").GetString(), "composer")];
    }

    private static async Task<List<PkgVersion>> FetchApache()
    {
        var html = await Http.GetStringAsync("https://www.apachelounge.com/download/");
        return Regex.Matches(html, @"/download/VS\d+/binaries/(httpd-([\d.]+)-\d+-Win64-VS\d+)\.zip", RegexOptions.IgnoreCase)
            .Select(m => new PkgVersion($"Apache {m.Groups[2].Value} ({m.Groups[1].Value.Split('-').Last()})",
                "https://www.apachelounge.com" + m.Value, m.Groups[1].Value))
            .DistinctBy(p => p.Url)
            .ToList();
    }

    private static async Task<List<PkgVersion>> FetchNginx()
    {
        var html = await Http.GetStringAsync("https://nginx.org/en/download.html");
        var versions = Regex.Matches(html, @"/download/nginx-([\d.]+)\.zip").Select(m => m.Groups[1].Value).Distinct().ToList();
        return versions.Take(4).Select((v, i) => new PkgVersion(
            $"Nginx {v}" + (i == 0 ? " (mainline)" : i == 1 ? L.T(" (estable)") : ""),
            $"https://nginx.org/download/nginx-{v}.zip", $"nginx-{v}")).ToList();
    }

    /// <summary>
    /// La página de descargas de MySQL no admite clientes automáticos, así que se prueba en su CDN oficial
    /// qué versiones existen: la última 8.4 (LTS) y la última 9.x (innovación).
    /// </summary>
    private static async Task<List<PkgVersion>> FetchMySql()
    {
        static string Url(string v) => $"https://cdn.mysql.com/Downloads/MySQL-{string.Join('.', v.Split('.').Take(2))}/mysql-{v}-winx64.zip";
        async Task<string?> Exists(string v)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Head, Url(v));
                using var res = await Http.SendAsync(req);
                return res.IsSuccessStatusCode ? v : null;
            }
            catch { return null; }
        }
        var lts = Enumerable.Range(0, 41).Select(p => $"8.4.{p}");
        var innovation = Enumerable.Range(1, 15).Select(m => $"9.{m}.0");
        var found = (await Task.WhenAll(lts.Concat(innovation).Select(Exists))).OfType<string>()
            .Select(System.Version.Parse).ToList();
        var result = new List<PkgVersion>();
        foreach (var best in new[] { found.Where(v => v.Major >= 9).DefaultIfEmpty().Max(), found.Where(v => v.Major == 8).DefaultIfEmpty().Max() })
            if (best != null)
                result.Add(new PkgVersion($"MySQL {best}" + (best.Major == 8 ? " (LTS)" : ""), Url(best.ToString()), $"mysql-{best}-winx64"));
        return result;
    }

    private static async Task<List<PkgVersion>> FetchMariaDb()
    {
        using var doc = await Json("https://downloads.mariadb.org/rest-api/mariadb/");
        var majors = doc.RootElement.GetProperty("major_releases").EnumerateArray()
            .Where(r => r.GetProperty("release_status").GetString() == "Stable")
            .Select(r => (Id: r.GetProperty("release_id").GetString()!,
                          Lts: r.TryGetProperty("release_support_type", out var t) && t.GetString() == "Long Term Support"))
            .Take(4).ToList();
        var lists = await Task.WhenAll(majors.Select(async m =>
        {
            try
            {
                using var rel = await Json($"https://downloads.mariadb.org/rest-api/mariadb/{m.Id}/latest/");
                foreach (var r in rel.RootElement.GetProperty("releases").EnumerateObject())
                    foreach (var f in r.Value.GetProperty("files").EnumerateArray())
                    {
                        var name = f.GetProperty("file_name").GetString()!;
                        if (!name.EndsWith("winx64.zip", StringComparison.OrdinalIgnoreCase)) continue;
                        var url = f.GetProperty("file_download_url").GetString()!.Replace("http://", "https://");
                        return new PkgVersion($"MariaDB {r.Name}" + (m.Lts ? " (LTS)" : ""), url, Path.GetFileNameWithoutExtension(name));
                    }
            }
            catch { /* esa rama no tiene descarga para Windows */ }
            return null;
        }));
        return lists.OfType<PkgVersion>().ToList();
    }

    /// <summary>
    /// postgresql.org dice cuál es la última versión de cada rama; EDB publica los binarios con un sufijo de compilación
    /// (-1, -2) y a veces un poco después: se prueba hacia atrás hasta encontrar el zip.
    /// </summary>
    private static async Task<List<PkgVersion>> FetchPostgres()
    {
        using var doc = await Json("https://www.postgresql.org/versions.json");
        var majors = doc.RootElement.EnumerateArray()
            .Where(v => v.GetProperty("supported").GetBoolean())
            .Select(v => (Major: int.Parse(v.GetProperty("major").GetString()!), Minor: int.Parse(v.GetProperty("latestMinor").GetString()!)))
            .Where(v => v.Major >= 15)
            .OrderByDescending(v => v.Major).ToList();
        static string Url(string v) => $"https://get.enterprisedb.com/postgresql/postgresql-{v}-windows-x64-binaries.zip";
        async Task<bool> Exists(string v)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Head, Url(v));
                using var res = await Http.SendAsync(req);
                return res.IsSuccessStatusCode;
            }
            catch { return false; }
        }
        var found = await Task.WhenAll(majors.Select(async m =>
        {
            for (int minor = m.Minor; minor >= Math.Max(0, m.Minor - 8); minor--)
                foreach (var build in new[] { 1, 2 })
                    if (await Exists($"{m.Major}.{minor}-{build}"))
                        return new PkgVersion($"PostgreSQL {m.Major}.{minor}", Url($"{m.Major}.{minor}-{build}"), $"postgresql-{m.Major}.{minor}");
            return null;
        }));
        return found.OfType<PkgVersion>().Take(4).ToList();
    }

    private static async Task<List<PkgVersion>> FetchMongo()
    {
        using var doc = await Json("https://downloads.mongodb.org/current.json");
        var result = new List<PkgVersion>();
        foreach (var v in doc.RootElement.GetProperty("versions").EnumerateArray())
        {
            if (!v.TryGetProperty("production_release", out var prod) || !prod.GetBoolean()) continue;
            var version = v.GetProperty("version").GetString()!;
            var dl = v.GetProperty("downloads").EnumerateArray().FirstOrDefault(d =>
                d.TryGetProperty("target", out var t) && t.GetString() == "windows" &&
                d.TryGetProperty("arch", out var a) && a.GetString() == "x86_64");
            if (dl.ValueKind != JsonValueKind.Object) continue;
            result.Add(new PkgVersion($"MongoDB {version}", dl.GetProperty("archive").GetProperty("url").GetString()!, $"mongodb-{version}"));
            if (result.Count >= 4) break;
        }
        return result;
    }

    private static async Task<List<PkgVersion>> FetchGitHub(string name, string repo, string assetPattern, Func<string, string> folder)
    {
        using var doc = await Json($"https://api.github.com/repos/{repo}/releases/latest");
        var tag = doc.RootElement.GetProperty("tag_name").GetString()!;
        var asset = doc.RootElement.GetProperty("assets").EnumerateArray()
            .Select(a => a.GetProperty("browser_download_url").GetString()!)
            .FirstOrDefault(u => Regex.IsMatch(Path.GetFileName(u), "^" + assetPattern + "$", RegexOptions.IgnoreCase));
        return asset == null ? [] : [new PkgVersion($"{name} {tag.TrimStart('v')}", asset, folder(tag))];
    }

    private static async Task<List<PkgVersion>> FetchPhpMyAdmin()
    {
        using var doc = await Json("https://www.phpmyadmin.net/home_page/version.json");
        var v = doc.RootElement.GetProperty("version").GetString();
        return
        [
            new($"phpMyAdmin {v}", $"https://files.phpmyadmin.net/phpMyAdmin/{v}/phpMyAdmin-{v}-all-languages.zip", "phpmyadmin"),
            new(L.T("phpMyAdmin 6.0 (de prueba, para PHP 8.4+)"), "https://files.phpmyadmin.net/snapshots/phpMyAdmin-6.0+snapshot-all-languages.zip", "phpmyadmin"),
        ];
    }

    private static void WritePhpMyAdminConfig(Config c, string dir)
    {
        var file = Path.Combine(dir, "config.inc.php");
        if (File.Exists(file)) return;
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)); // 32 caracteres
        File.WriteAllText(file, $$"""
            <?php
            // Generado por Servix.
            $cfg['blowfish_secret'] = '{{secret}}';
            $i = 1;
            $cfg['Servers'][$i]['host'] = '127.0.0.1';
            $cfg['Servers'][$i]['port'] = '{{c.MySqlPort}}';
            $cfg['Servers'][$i]['auth_type'] = 'cookie';
            $cfg['Servers'][$i]['AllowNoPassword'] = true;
            $cfg['TempDir'] = __DIR__ . '/tmp';

            """);
        Directory.CreateDirectory(Path.Combine(dir, "tmp"));
    }

    // ───────────────────────────── Instalación ─────────────────────────────
    public static string SingleFolder(string dir)
    {
        var dirs = Directory.GetDirectories(dir);
        return dirs.Length == 1 && Directory.GetFiles(dir).Length == 0 ? dirs[0] : dir;
    }

    /// <summary>Descarga e instala una versión. Devuelve la carpeta instalada.</summary>
    /// <summary>Versión que se instala por defecto: la LTS si la hay; si no, la última que no sea una x.0 recién salida.</summary>
    public static PkgVersion? Recommended(IReadOnlyList<PkgVersion> versions) =>
        versions.FirstOrDefault(v => v.Label.Contains("LTS"))
        ?? versions.FirstOrDefault(v => !v.Label.TrimEnd().EndsWith(".0"))
        ?? versions.FirstOrDefault();

    /// <summary>Instala la versión recomendada de un paquete (sin ventana: "servix add"). Devuelve false si falló.</summary>
    public static async Task<bool> InstallRecommended(Package p, Config c, Action<string> log)
    {
        if (p.Replaces && p.Installed(c).Length > 0) { log(L.T($"{p.Name} ya está instalado.")); return true; }
        var v = Recommended(await p.Fetch());
        if (v == null) { log(L.T($"{p.Name}: no se encontró ninguna versión para descargar.")); return false; }
        if (p.IsInstalled(c, v)) { log(L.T($"{v.Label} ya está instalado.")); return true; }
        try
        {
            await Install(p, v, c, log, new Progress<(long, long?)>(), CancellationToken.None);
            return true;
        }
        catch (Exception ex)
        {
            log(L.T($"{v.Label}: no se pudo instalar: {ex.Message}"));
            return false;
        }
    }

    public static async Task<string> Install(Package p, PkgVersion v, Config c, Action<string> log,
        IProgress<(long Done, long? Total)> progress, CancellationToken ct)
    {
        var target = p.Target(c, v);
        if (p.IsInstalled(c, v)) throw new InvalidOperationException(L.T($"{v.Label} ya está instalado."));

        var downloads = Path.Combine(Paths.Tmp, "downloads");
        Directory.CreateDirectory(downloads);
        var file = Path.Combine(downloads, Regex.Replace(Path.GetFileName(new Uri(v.Url).LocalPath), @"[^\w.\-+]", "_"));

        log(L.T($"Quick add: descargando {v.Label}..."));
        await Download(v.Url, file, progress, ct);
        if (v.Sha256 != null)
        {
            await using var fs = File.OpenRead(file);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
            if (!hash.Equals(v.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(L.T("La descarga está dañada (la firma SHA-256 no coincide). Intenta de nuevo."));
        }

        var work = Path.Combine(Paths.Tmp, "qa-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string source;
            if (p.FileName != null)
            {
                source = Path.Combine(work, "content");
                Directory.CreateDirectory(source);
                File.Copy(file, Path.Combine(source, p.FileName));
            }
            else
            {
                log(L.T("Quick add: descomprimiendo..."));
                var extract = Path.Combine(work, "extract");
                if (file.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)) await Extract7z(c, file, extract, log, ct);
                else await Task.Run(() => ZipFile.ExtractToDirectory(file, extract), ct);
                source = p.Root(extract);
                if (!Directory.Exists(source)) throw new InvalidDataException(L.T("El archivo descargado no tiene el formato esperado."));
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (p.Replaces && Directory.Exists(target))
            {
                if (p.FileName != null)
                {
                    // Solo se reemplaza ese archivo; el resto de la carpeta (composer.bat, etc.) se mantiene.
                    File.Copy(Path.Combine(source, p.FileName), Path.Combine(target, p.FileName), overwrite: true);
                    source = target;
                }
                else
                {
                    foreach (var keep in p.Keep)
                        if (File.Exists(Path.Combine(target, keep)))
                            File.Copy(Path.Combine(target, keep), Path.Combine(source, keep), overwrite: true);
                    var old = Path.Combine(work, "old");
                    Directory.Move(target, old);
                }
            }
            if (source != target) MoveDir(source, target);
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { /* temporal */ }
            try { File.Delete(file); } catch { /* temporal */ }
        }

        if (p.After != null) await p.After(c, target, log);
        log(L.T($"Quick add: {v.Label} instalado en {target}."));
        return target;
    }

    /// <summary>
    /// Los .7z (RubyInstaller) se descomprimen con 7zr.exe, el extractor oficial de 7-Zip (600 KB).
    /// Se descarga una sola vez a bin\7zip.
    /// </summary>
    private static async Task Extract7z(Config c, string file, string dest, Action<string> log, CancellationToken ct)
    {
        var exe = Path.Combine(c.BinRoot, "7zip", "7zr.exe");
        if (!File.Exists(exe))
        {
            log(L.T("Quick add: descargando el extractor de 7-Zip (7zr.exe, una sola vez)..."));
            Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
            await Download("https://www.7-zip.org/a/7zr.exe", exe, new Progress<(long, long?)>(_ => { }), ct);
        }
        Directory.CreateDirectory(dest);
        var (code, output) = await Task.Run(() => Proc.Run(exe, $"x \"{file}\" -o\"{dest}\" -y", 600000), ct);
        if (code != 0) throw new InvalidDataException(L.T("No se pudo descomprimir el .7z: ") + output.Trim());
    }

    private static void MoveDir(string from, string to)
    {
        try { Directory.Move(from, to); }
        catch (IOException) { Paths.CopyDir(from, to); } // otra unidad
    }

    private static async Task Download(string url, string file, IProgress<(long, long?)> progress, CancellationToken ct)
    {
        using var res = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        res.EnsureSuccessStatusCode();
        var total = res.Content.Headers.ContentLength;
        await using var input = await res.Content.ReadAsStreamAsync(ct);
        await using var output = File.Create(file);
        var buffer = new byte[1 << 16];
        long done = 0, lastReport = 0;
        int n;
        while ((n = await input.ReadAsync(buffer, ct)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, n), ct);
            done += n;
            if (done - lastReport > 256 * 1024 || done == total) { progress.Report((done, total)); lastReport = done; }
        }
        progress.Report((done, total));
    }
}
