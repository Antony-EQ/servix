using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Servix;

/// <summary>
/// Xdebug con un clic: descarga desde xdebug.org la DLL que corresponde a la versión de PHP (8.3, 8.4...),
/// a su tipo (TS/NTS) y a su compilador (vc15, vs16, vs17), comprueba su SHA-256 y la deja en ext\php_xdebug.dll.
/// Activarlo agrega zend_extension=xdebug y un bloque [xdebug] listo para VS Code (puerto 9003).
/// </summary>
public static class Xdebug
{
    private const string Historical = "https://xdebug.org/download/historical";
    public const int Port = 9003;
    private const string BlockStart = "; --- Servix: Xdebug ---";
    private const string BlockEnd = "; --- fin Xdebug ---";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var h = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromMinutes(5),
        };
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"Servix/{L.Version}");
        // xdebug.org a veces envía más bytes de los que anuncia y la conexión queda inservible: una por petición.
        h.DefaultRequestHeaders.ConnectionClose = true;
        return h;
    }

    public static string DllPath(string phpDir) => Path.Combine(phpDir, "ext", "php_xdebug.dll");

    public static bool IsInstalled(string phpDir) => File.Exists(DllPath(phpDir));

    public static bool IsEnabled(string phpDir) =>
        PhpExtensions.List(phpDir).Any(e => e.Name == "xdebug" && e.Enabled);

    private sealed record Build(Version Xdebug, bool Stable, string Php, bool Ts, string Compiler, string Url, string Sha256);

    /// <summary>
    /// Versión de PHP (8.3), si es TS y su compilador (vs16). Se pregunta a php.exe -v
    /// ("PHP 8.3.37 (cli) (... ZTS Visual C++ 2019 x64)"); si no responde, se deduce del nombre de la carpeta.
    /// </summary>
    private static (string Php, bool Ts, string? Compiler) Describe(string phpDir)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(phpDir, "php.exe"), "-n -v")
            {
                UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true, WorkingDirectory = phpDir,
            };
            using var p = System.Diagnostics.Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10_000);
            var v = Regex.Match(output, @"^PHP (\d+)\.(\d+)\.\d+.*?\((?<ts>NTS|ZTS)[^)]*?Visual C\+\+ (?<year>\d{4})");
            if (v.Success)
            {
                var compiler = v.Groups["year"].Value switch
                {
                    "2015" => "vc14", "2017" => "vc15", "2019" => "vs16", "2022" => "vs17", _ => null,
                };
                return ($"{v.Groups[1].Value}.{v.Groups[2].Value}", v.Groups["ts"].Value == "ZTS", compiler);
            }
        }
        catch { /* se usa el nombre de la carpeta */ }

        var name = Path.GetFileName(phpDir).ToLowerInvariant();
        var m = Regex.Match(name, @"(\d+)\.(\d+)");
        if (!m.Success) throw new InvalidOperationException(L.T("No se reconoce la versión de PHP de esta carpeta."));
        var c = Regex.Match(name, @"\b(vc|vs)(\d+)\b");
        return ($"{m.Groups[1].Value}.{m.Groups[2].Value}", !name.Contains("nts"), c.Success ? c.Value : null);
    }

    /// <summary>Compilador habitual de cada versión de PHP para Windows (si la carpeta no lo dice).</summary>
    private static string DefaultCompiler(string php) =>
        Version.Parse(php) switch
        {
            var v when v < new Version(7, 2) => "vc14",
            var v when v < new Version(8, 0) => "vc15",
            var v when v < new Version(8, 4) => "vs16",
            _ => "vs17",
        };

    private static async Task<List<Build>> FetchBuilds()
    {
        var html = await Http.GetStringAsync(Historical);
        var list = new List<Build>();
        foreach (Match m in Regex.Matches(html,
                     @"SHA256:&nbsp;(?<sha>[0-9a-f]{64})""\s+href='(?<path>/files/php_xdebug-(?<x>[0-9.]+)(?<pre>[a-zA-Z]+\d*)?-(?<php>\d+\.\d+)-(?<rest>[a-z0-9-]+?)-x86_64\.dll)'"))
        {
            var parts = m.Groups["rest"].Value.Split('-');
            var compiler = parts.FirstOrDefault(p => Regex.IsMatch(p, @"^(vc|vs)\d+$"));
            if (compiler == null || !Version.TryParse(m.Groups["x"].Value, out var xv)) continue;
            list.Add(new Build(xv, !m.Groups["pre"].Success, m.Groups["php"].Value, !parts.Contains("nts"), compiler,
                "https://xdebug.org" + m.Groups["path"].Value, m.Groups["sha"].Value));
        }
        return list;
    }

    /// <summary>Descarga e instala la versión estable más nueva de Xdebug para esa carpeta de PHP. Devuelve la versión.</summary>
    public static async Task<string> InstallAsync(string phpDir, Action<string> log)
    {
        var (php, ts, compiler) = Describe(phpDir);
        compiler ??= DefaultCompiler(php);
        log(L.T($"Xdebug: buscando la versión para PHP {php} ({(ts ? "TS" : "NTS")}, {compiler})..."));
        var builds = await FetchBuilds();
        var match = builds.Where(b => b.Php == php && b.Ts == ts && b.Compiler == compiler)
            .OrderByDescending(b => b.Stable).ThenByDescending(b => b.Xdebug).FirstOrDefault()
            ?? throw new InvalidOperationException(L.T($"xdebug.org no tiene Xdebug para PHP {php} ({(ts ? "TS" : "NTS")}, {compiler})."));

        log(L.T($"Xdebug: descargando {match.Xdebug}..."));
        var bytes = await Http.GetByteArrayAsync(match.Url);
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(match.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(L.T("El archivo descargado no coincide con el publicado (SHA-256). No se instaló."));

        var dll = DllPath(phpDir);
        Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
        var tmp = dll + ".new";
        await File.WriteAllBytesAsync(tmp, bytes);
        File.Move(tmp, dll, overwrite: true); // si Apache la tiene cargada, falla: hay que apagarlo antes
        return match.Xdebug.ToString();
    }

    /// <summary>Activa o desactiva Xdebug en el php.ini de esa carpeta (con su bloque de configuración).</summary>
    public static void Set(string phpDir, bool enable)
    {
        PhpExtensions.Set(phpDir, "xdebug", enable);
        if (enable) lock (PhpMail.IniLock) EnsureSettings(Path.Combine(phpDir, "php.ini"));
    }

    /// <summary>
    /// Agrega la configuración de Xdebug si el php.ini no tiene ya una propia (xdebug.mode): depuración en cada
    /// petición (start_with_request=yes) hacia 127.0.0.1:9003, sin avisos ni demora cuando el editor no está escuchando.
    /// </summary>
    private static void EnsureSettings(string ini)
    {
        var lines = File.ReadAllLines(ini).ToList();
        if (lines.Any(l => l.Trim() == BlockStart)) return;
        if (lines.Any(l => Regex.IsMatch(l, @"^\s*xdebug\.mode\s*=", RegexOptions.IgnoreCase))) return; // configuración propia
        lines.AddRange([
            "",
            BlockStart,
            "[xdebug]",
            "xdebug.mode=debug,develop",
            "xdebug.start_with_request=yes",
            "xdebug.client_host=127.0.0.1",
            $"xdebug.client_port={Port}",
            // En Windows, conectar a un puerto cerrado tarda: sin esto cada página espera 200 ms si el editor no escucha.
            "xdebug.connect_timeout_ms=20",
            "xdebug.log_level=0",
            BlockEnd,
        ]);
        File.WriteAllLines(ini, lines);
    }

    /// <summary>
    /// Crea .vscode\launch.json en el proyecto con la configuración "Escuchar Xdebug". Si ya existe, agrega la
    /// configuración sin tocar las demás. Devuelve false si ya la tenía.
    /// </summary>
    public static bool WriteVsCodeLaunch(string projectDir)
    {
        var dir = Path.Combine(projectDir, ".vscode");
        var file = Path.Combine(dir, "launch.json");
        JsonObject root;
        if (File.Exists(file))
        {
            // launch.json admite comentarios y comas finales.
            var node = JsonNode.Parse(File.ReadAllText(file),
                documentOptions: new System.Text.Json.JsonDocumentOptions
                {
                    CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true,
                });
            root = node as JsonObject ?? throw new InvalidDataException(L.T(".vscode\\launch.json no tiene el formato esperado."));
        }
        else root = new JsonObject { ["version"] = "0.2.0" };

        if (root["configurations"] is not JsonArray configs) root["configurations"] = configs = [];
        if (configs.OfType<JsonObject>().Any(c => (string?)c["type"] == "php" && c["port"]?.GetValue<int>() == Port))
            return false;
        configs.Add(new JsonObject
        {
            ["name"] = L.T("Escuchar Xdebug (Servix)"),
            ["type"] = "php",
            ["request"] = "launch",
            ["port"] = Port,
        });
        Directory.CreateDirectory(dir);
        // Si el archivo ya existía, se inserta la configuración en el texto (así se conservan comentarios y formato).
        if (File.Exists(file))
        {
            var text = File.ReadAllText(file);
            var at = Regex.Match(text, @"""configurations""\s*:\s*\[");
            if (at.Success)
            {
                var entry = configs[^1]!.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true })
                    .Replace("\n", "\n    ");
                File.WriteAllText(file, text.Insert(at.Index + at.Length, "\n    " + entry + ","));
                return true;
            }
        }
        File.WriteAllText(file, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        return true;
    }
}
