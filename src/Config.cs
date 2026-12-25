using System.Text.Json;
using System.Text.RegularExpressions;

namespace Servix;

/// <summary>Configuración guardada en servix.json, en la raíz de Servix.</summary>
public class Config
{
    public string BinRoot { get; set; } = Path.Combine(Paths.Root, "bin");
    public string WwwRoot { get; set; } = Path.Combine(Paths.Root, "www");
    public string MySqlDataDir { get; set; } = Path.Combine(Paths.Root, "data", "mysql");
    /// <summary>Terminación antigua (".test"). Se mantiene por compatibilidad: si HostPattern está vacío, se usa esta.</summary>
    public string HostSuffix { get; set; } = ".test";
    /// <summary>Patrón del dominio de cada sitio: {name} es el nombre de la carpeta. Ej.: {name}.test, {name}.dev.com.</summary>
    public string HostPattern { get; set; } = "";

    public string EffectiveHostPattern => string.IsNullOrWhiteSpace(HostPattern) ? "{name}" + HostSuffix : HostPattern;

    /// <summary>Dominio del sitio para una carpeta de www.</summary>
    public string SiteHost(string name) => EffectiveHostPattern.Replace("{name}", name);

    public int ApachePort { get; set; } = 80;
    public bool SslEnabled { get; set; }
    public int ApacheSslPort { get; set; } = 443;
    public int MySqlPort { get; set; } = 3306;
    public string MySqlRootPassword { get; set; } = "";
    /// <summary>Copias automáticas de MySQL en backups\mysql.</summary>
    public bool MySqlBackupEnabled { get; set; } = true;
    public int MySqlBackupHours { get; set; } = 8;
    public int MySqlBackupKeep { get; set; } = 5;
    public int MailpitSmtpPort { get; set; } = 1025;
    public int MailpitWebPort { get; set; } = 8025;

    // Servicios habilitados (los deshabilitados no aparecen ni se inician)
    public bool ApacheEnabled { get; set; } = true;
    public bool MySqlEnabled { get; set; } = true;
    public bool MailpitEnabled { get; set; } = true;
    public bool NginxEnabled { get; set; }
    public bool RedisEnabled { get; set; }
    public bool MemcachedEnabled { get; set; }
    public bool MariaDbEnabled { get; set; }
    public bool PostgresEnabled { get; set; }
    public bool MongoEnabled { get; set; }

    public int NginxPort { get; set; } = 8080;
    public int NginxSslPort { get; set; } = 8443;
    /// <summary>Primer puerto de los procesos php-cgi que usa Nginx (se usan 4 consecutivos).</summary>
    public int PhpCgiPort { get; set; } = 9001;
    public int RedisPort { get; set; } = 6379;
    public int MemcachedPort { get; set; } = 11211;
    /// <summary>3307: el 3306 es de MySQL. 5433: el 5432 suele tenerlo un PostgreSQL instalado en Windows.</summary>
    public int MariaDbPort { get; set; } = 3307;
    public int PostgresPort { get; set; } = 5433;
    public int MongoPort { get; set; } = 27017;
    public string? MariaDbVersion { get; set; }
    public string? PostgresVersion { get; set; }
    public string? MongoVersion { get; set; }

    /// <summary>Nombre de carpeta dentro de bin\php, bin\apache, bin\mysql. Vacío = la más nueva.</summary>
    public string? PhpVersion { get; set; }
    public string? ApacheVersion { get; set; }
    public string? MySqlVersion { get; set; }
    /// <summary>Versiones de Node.js y Python que usa la Terminal (carpeta en bin\nodejs, bin\python).</summary>
    public string? NodeVersion { get; set; }
    public string? PythonVersion { get; set; }
    public string? RubyVersion { get; set; }
    public string? GoVersion { get; set; }
    /// <summary>PHP propio de algunos sitios: nombre del sitio → carpeta de bin\php. Los demás usan PhpVersion.</summary>
    public Dictionary<string, string> SitePhp { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Sitios que redirigen a un puerto local (nombre → puerto): miapp.test → localhost:3000.</summary>
    public Dictionary<string, int> ProxySites { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Comandos que Servix ejecuta cada cierto tiempo (Tareas programadas).</summary>
    public List<ScheduledTask> Tasks { get; set; } = [];

    /// <summary>Sitios abiertos en la red local (nombre del sitio → puerto), para verlos desde el móvil.</summary>
    public Dictionary<string, int> LanSites { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool StartAllOnLaunch { get; set; }
    public bool CloseToTray { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; }
    /// <summary>Al abrirse (y una vez al día), Servix consulta en GitHub si hay una versión nueva.</summary>
    public bool CheckUpdates { get; set; } = true;
    /// <summary>Si un servicio encendido se cierra solo, Servix avisa y lo vuelve a encender.</summary>
    public bool WatchServices { get; set; } = true;
    /// <summary>Versión que el usuario decidió omitir (no se vuelve a avisar de ella).</summary>
    public string? SkippedVersion { get; set; }
    /// <summary>auto | cmder | wt | cmd</summary>
    public string Terminal { get; set; } = "auto";
    /// <summary>Ctrl + (tecla a la izquierda del 1) abre, trae o esconde la terminal desde cualquier programa.</summary>
    public bool TerminalHotkey { get; set; } = true;
    /// <summary>Idioma de la interfaz: "auto" (el de Windows), "es" o "en".</summary>
    public string Language { get; set; } = "auto";
    /// <summary>Tema de la interfaz: "auto" (el de Windows), "light" u "dark".</summary>
    public string Theme { get; set; } = "auto";
    /// <summary>Carpetas que Servix agregó al PATH de Windows (separadas por ;). Vacío = no está en el PATH.</summary>
    public string WindowsPath { get; set; } = "";
    /// <summary>Con qué se comparten los sitios: "cloudflare" (sin cuenta) o "ngrok".</summary>
    public string ShareProvider { get; set; } = "cloudflare";

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public Config Clone() => JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(this, JsonOpts))!;

    /// <summary>Copia todos los valores de otra instancia (los servicios conservan la misma referencia).</summary>
    public void CopyFrom(Config other)
    {
        foreach (var p in typeof(Config).GetProperties().Where(p => p.CanRead && p.CanWrite))
            p.SetValue(this, p.GetValue(other));
    }

    /// <summary>¿Alguna ruta sigue apuntando a otra instalación (p. ej. C:\laragon)?</summary>
    public bool UsesExternalPaths(out string? externalRoot)
    {
        static bool Inside(string p) => p.StartsWith(Paths.Root + "\\", StringComparison.OrdinalIgnoreCase);
        // bin y www cuelgan de la raíz externa; los datos, un nivel más abajo (data\mysql-x).
        externalRoot =
            !Inside(BinRoot) ? Path.GetDirectoryName(BinRoot.TrimEnd('\\')) :
            !Inside(WwwRoot) ? Path.GetDirectoryName(WwwRoot.TrimEnd('\\')) :
            !Inside(MySqlDataDir) ? Path.GetDirectoryName(Path.GetDirectoryName(MySqlDataDir.TrimEnd('\\'))) :
            null;
        return externalRoot != null;
    }

    public static Config Load()
    {
        Directory.CreateDirectory(Paths.Root);
        try
        {
            if (File.Exists(Paths.ConfigFile))
                return JsonSerializer.Deserialize<Config>(File.ReadAllText(Paths.ConfigFile)) ?? new Config();
        }
        catch { /* archivo dañado: se usan valores por defecto */ }

        var c = new Config();
        c.Save();
        return c;
    }

    public void Save() => File.WriteAllText(Paths.ConfigFile, JsonSerializer.Serialize(this, JsonOpts));
}

/// <summary>
/// Estructura propia de Servix:
///   Root\app\  (el programa)   Root\bin\  Root\www\  Root\data\  Root\etc\  Root\logs\  Root\tmp\  Root\servix.json
/// Si el ejecutable no está en una carpeta "app", la raíz es la carpeta del ejecutable.
/// </summary>
public static class Paths
{
    private static string ExeDir => AppContext.BaseDirectory.TrimEnd('\\');

    public static string Root => string.Equals(Path.GetFileName(ExeDir), "app", StringComparison.OrdinalIgnoreCase)
        ? Path.GetDirectoryName(ExeDir)!
        : ExeDir;

    public static string Home => Root;
    public static string ConfigFile => Path.Combine(Root, "servix.json");
    public static string Etc => Path.Combine(Root, "etc");
    public static string ApacheConf => Path.Combine(Etc, "apache", "httpd.conf");
    public static string ApacheSites => Path.Combine(Etc, "apache", "sites");   // generados automáticamente
    public static string ApacheCustom => Path.Combine(Etc, "apache", "custom"); // tus .conf propios
    public static string MySqlIni => Path.Combine(Etc, "mysql", "my.ini");
    public static string Logs => Path.Combine(Root, "logs");
    public static string Tmp => Path.Combine(Root, "tmp");

    /// <summary>
    /// Versiones anteriores guardaban servix.json y etc\ dentro de app\. Se pasan a la raíz una sola vez
    /// (incluye los certificados SSL, así que la confianza ya instalada se conserva).
    /// </summary>
    public static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }

    /// <summary>Apache y MySQL prefieren barras normales en rutas de Windows.</summary>
    public static string Fwd(string p) => p.Replace('\\', '/');
}

/// <summary>Detecta las versiones instaladas en bin\&lt;tipo&gt;\&lt;carpeta&gt;.</summary>
public static class Versions
{
    public static string Number(string folder)
    {
        var m = Regex.Match(folder, @"\d+(\.\d+)+");
        return m.Success ? m.Value : folder;
    }

    public static string[] List(string binRoot, string kind, Func<string, bool>? valid = null)
    {
        var dir = Path.Combine(binRoot, kind);
        if (!Directory.Exists(dir)) return [];
        return Directory.GetDirectories(dir)
            .Where(d => valid == null || valid(d))
            .Select(d => Path.GetFileName(d))
            .OrderByDescending(n => System.Version.TryParse(Number(n), out var v) ? v : new System.Version(0, 0))
            .ToArray();
    }

    /// <summary>Devuelve la ruta completa de la versión elegida, o la más nueva si no hay elección válida.</summary>
    public static string? Resolve(string binRoot, string kind, string? chosen, Func<string, bool>? valid = null)
    {
        var all = List(binRoot, kind, valid);
        var name = chosen != null && all.Contains(chosen) ? chosen : all.FirstOrDefault();
        return name == null ? null : Path.Combine(binRoot, kind, name);
    }

    public static bool IsApachePhp(string phpDir) =>
        Directory.GetFiles(phpDir, "php*apache2_4.dll").Length > 0;
}
