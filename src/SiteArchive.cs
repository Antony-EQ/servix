using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Servix;

/// <summary>Resumen guardado dentro del .zip exportado (servix-site.json).</summary>
/// <param name="Engine">Motor de la base de datos (mysql, mariadb, postgres). Null en los .zip de la v0.5.2: MySQL.</param>
/// <param name="Settings">Ajustes del sitio en Servix (móvil, tareas, configuración propia). Null si no tiene o es de la v0.5.2.</param>
public sealed record SiteManifest(
    string Name, string Host, string Url, string? Database, string? Php, int ProxyPort, string ServixVersion, DateTime Exported,
    string? Engine = null, SiteSettings? Settings = null);

/// <summary>
/// Exportar e importar un sitio completo en un .zip: sus archivos (sin node_modules ni vendor, que se reinstalan)
/// y su base de datos (MySQL, MariaDB o PostgreSQL), para llevarlo a otra PC o pasárselo a un compañero.
/// </summary>
public static class SiteArchive
{
    public const string ManifestFile = "servix-site.json";
    public const string DatabaseFile = "database.sql";
    private const string FilesPrefix = "files/";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Carpetas que no se exportan (solo en la raíz del proyecto): se regeneran con npm/Composer al importar.</summary>
    internal static bool Skip(string relative, string root)
    {
        var parts = relative.Replace('\\', '/').Split('/');
        if (parts.Length == 0) return false;
        var top = parts[0];
        if (top.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) return File.Exists(Path.Combine(root, "package.json"));
        if (top.Equals("vendor", StringComparison.OrdinalIgnoreCase)) return File.Exists(Path.Combine(root, "composer.json"));
        return false;
    }

    // ───────────── Exportar ─────────────

    /// <summary>Enciende el servicio si está instalado y apagado. Devuelve si quedó encendido.</summary>
    private static async Task<bool> EnsureRunning(SiteDb e, string why, Action<string> log)
    {
        if (!e.Installed) return false;
        if (!e.Service.IsRunning)
        {
            log(L.T($"Encendiendo {e.Title} para {why} la base de datos..."));
            await e.Service.StartAsync(log);
        }
        return e.Service.IsRunning;
    }

    public static async Task ExportAsync(Config c, SiteDbServices dbs, Site site, string? php, string zipPath, Action<string> log)
    {
        var folder = site.Folder;
        string? db = null;
        SiteDb? engine = null;
        if (folder.Length > 0)
        {
            var found = SiteDb.Detect(folder, site.Name, c, (_, _) => false);
            if (found == null)
            {
                // El proyecto no dice qué base usa: se busca una con su nombre (MySQL se enciende, como siempre).
                await EnsureRunning(SiteDb.For(SiteDb.MySqlId, dbs, c), L.T("exportar"), log);
                found = SiteDb.Detect(folder, site.Name, c, (e, n) => SiteDb.For(e, dbs, c).Exists(n));
            }
            if (found is var (id, name, _))
            {
                engine = SiteDb.For(id, dbs, c);
                if (!engine.Installed)
                    log(L.T($"Exportar: el sitio usa {engine.Title}, que no está instalado; se exporta sin la base de datos."));
                else if (!await EnsureRunning(engine, L.T("exportar"), log))
                    log(L.T($"Exportar: {engine.Title} no arrancó; se exporta sin la base de datos."));
                else if (!engine.Exists(name))
                    log(L.T($"Exportar: no existe la base de datos '{name}' en {engine.Title}; se exporta sin ella."));
                else db = name;
            }
        }

        await Task.Run(() =>
        {
            var tmp = zipPath + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                int files = 0;
                if (folder.Length > 0)
                {
                    // Se incluyen los ocultos (.env, .htaccess) pero no se siguen los enlaces de dentro (evita bucles).
                    log(L.T($"Exportar: copiando los archivos de {site.Host}..."));
                    var last = DateTime.Now;
                    foreach (var file in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
                    {
                        var rel = Path.GetRelativePath(folder, file);
                        if (Skip(rel, folder)) continue;
                        zip.CreateEntryFromFile(file, FilesPrefix + rel.Replace('\\', '/'), CompressionLevel.Optimal);
                        files++;
                        if (DateTime.Now - last > TimeSpan.FromSeconds(3)) { log(L.T($"Exportar: {files} archivos...")); last = DateTime.Now; }
                    }
                }
                if (db != null)
                {
                    log(L.T($"Exportar: copiando la base de datos '{db}' de {engine!.Title}..."));
                    var sql = Path.Combine(Paths.Tmp, "export-" + Guid.NewGuid().ToString("N")[..8] + ".sql");
                    Directory.CreateDirectory(Paths.Tmp);
                    try
                    {
                        var (code, output) = engine.Dump(db, sql);
                        if (code != 0) throw new InvalidOperationException(L.T($"No se pudo exportar la base de datos '{db}': {output.Trim()}"));
                        zip.CreateEntryFromFile(sql, DatabaseFile, CompressionLevel.Optimal);
                    }
                    finally { try { File.Delete(sql); } catch { } }
                }
                var settings = SiteSettings.Capture(c, site);
                settings?.WriteFiles(zip, site.Host);
                var manifest = new SiteManifest(site.Name, site.Host, $"{(c.SslEnabled ? "https" : "http")}://{site.Host}", db, php,
                    site.ProxyPort, L.Version, DateTime.Now, db != null ? engine!.Id : null, settings);
                using (var w = new StreamWriter(zip.CreateEntry(ManifestFile).Open()))
                    w.Write(JsonSerializer.Serialize(manifest, Json));
                log(L.T($"Exportar: {files} archivos{(db != null ? L.T($" y la base de datos '{db}'") : "")}."));
            }
            if (File.Exists(zipPath)) File.Delete(zipPath);
            File.Move(tmp, zipPath);
        });
        var mb = new FileInfo(zipPath).Length / 1048576.0;
        log(L.T($"Sitio exportado: {zipPath} ({mb:0.0} MB)."));
    }

    // ───────────── Importar ─────────────

    public static SiteManifest ReadManifest(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var entry = zip.GetEntry(ManifestFile) ?? throw new InvalidDataException(L.T("Ese archivo no es un sitio exportado por Servix."));
        using var r = new StreamReader(entry.Open());
        return JsonSerializer.Deserialize<SiteManifest>(r.ReadToEnd()) ?? throw new InvalidDataException(L.T("Ese archivo no es un sitio exportado por Servix."));
    }

    /// <summary>Nombre libre para la base de datos: el original, o con _2, _3... si ya existe otra con ese nombre.</summary>
    internal static string FreeDatabaseName(string wanted, Func<string, bool> exists)
    {
        if (!exists(wanted)) return wanted;
        for (int i = 2; ; i++) if (!exists($"{wanted}_{i}")) return $"{wanted}_{i}";
    }

    /// <param name="name">Nombre de la carpeta en www (puede ser distinto del original).</param>
    /// <returns>La carpeta del sitio importado.</returns>
    /// <summary>Motor que necesita el sitio exportado (null si no lleva base de datos).</summary>
    public static SiteDb? EngineFor(SiteManifest manifest, SiteDbServices dbs, Config c) =>
        manifest.Database == null ? null : SiteDb.For(manifest.Engine, dbs, c);

    /// <param name="enableTasks">Activar las tareas programadas del sitio (ejecutan comandos: hay que confirmarlo).</param>
    public static async Task<string> ImportAsync(Config c, SiteDbServices dbs, string zipPath, string name, string devPath, Action<string> log,
        bool enableTasks = false)
    {
        var manifest = ReadManifest(zipPath);
        // Antes de tocar nada: si falta el motor, no se importa a medias.
        var engine = EngineFor(manifest, dbs, c);
        if (engine is { Installed: false })
            throw new InvalidOperationException(L.T($"El sitio usa {engine.Title}, que no está instalado en esta PC. Instálalo con Quick add (o \"servix add {engine.QuickAddId}\") y vuelve a importarlo."));
        var dir = ProjectCreator.DirFor(c, name);
        var newUrl = $"{(c.SslEnabled ? "https" : "http")}://{c.SiteHost(name)}";
        bool hasFiles, hasDb;
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            hasFiles = zip.Entries.Any(e => e.FullName.StartsWith(FilesPrefix));
            hasDb = zip.GetEntry(DatabaseFile) != null;
        }

        if (hasFiles) log(L.T($"Importar: descomprimiendo en www\\{name}..."));
        await Task.Run(() =>
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
            foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith(FilesPrefix) && e.Name.Length > 0))
            {
                var target = Path.GetFullPath(Path.Combine(dir, e.FullName[FilesPrefix.Length..]));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // rutas que intentan salir de la carpeta
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                e.ExtractToFile(target, overwrite: true);
            }
        });

        // Sitio que solo redirige a un puerto (Node, Vite...).
        if (manifest.ProxyPort > 0)
        {
            c.ProxySites[name] = manifest.ProxyPort;
            c.Save();
        }

        // Misma versión de PHP que en la otra PC, si está instalada aquí.
        if (manifest.Php != null && Directory.Exists(Path.Combine(c.BinRoot, "php", manifest.Php)))
        {
            c.SitePhp[name] = manifest.Php;
            c.Save();
        }
        else if (manifest.Php != null)
            log(L.T($"Importar: el sitio usaba {manifest.Php}, que no está instalado aquí; usará la versión de PHP de Servix."));

        // Ajustes del sitio en Servix (configuración propia, móvil, tareas).
        if (manifest.Settings is { IsEmpty: false } settings
            && VirtualHosts.Scan(c).FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is Site imported)
        {
            using var zip = ZipFile.OpenRead(zipPath);
            settings.Apply(c, zip, manifest.Host, manifest.Name, imported, enableTasks, log);
        }

        string? db = null;
        if (hasDb && manifest.Database != null && engine != null)
        {
            // El sitio lo necesita: el servicio queda activado (con su tarjeta en la ventana).
            if (engine.Id == SiteDb.MariaDbId && !c.MariaDbEnabled) { c.MariaDbEnabled = true; c.Save(); }
            if (engine.Id == SiteDb.PostgresId && !c.PostgresEnabled) { c.PostgresEnabled = true; c.Save(); }
            if (!await EnsureRunning(engine, L.T("importar"), log))
                throw new InvalidOperationException(L.T($"{engine.Title} no arrancó: los archivos se importaron, pero la base de datos no."));
            db = FreeDatabaseName(manifest.Database, engine.Exists);
            if (db != manifest.Database) log(L.T($"Importar: ya existe una base de datos '{manifest.Database}'; se usará '{db}'."));
            if (!engine.Create(db, log)) throw new InvalidOperationException(L.T($"No se pudo crear la base de datos '{db}'."));
            log(L.T($"Importar: cargando la base de datos '{db}'..."));
            var sql = Path.Combine(Paths.Tmp, "import-" + Guid.NewGuid().ToString("N")[..8] + ".sql");
            Directory.CreateDirectory(Paths.Tmp);
            try
            {
                using (var zip = ZipFile.OpenRead(zipPath)) zip.GetEntry(DatabaseFile)!.ExtractToFile(sql);
                var (code, output) = await Task.Run(() => engine.Load(db, sql));
                if (code != 0) throw new InvalidOperationException(L.T($"No se pudo cargar la base de datos: {output.Trim()}"));
            }
            finally { try { File.Delete(sql); } catch { } }
        }

        if (hasFiles)
        {
            // Configuración del proyecto: base de datos y dirección de esta PC.
            var wpConfig = Path.Combine(dir, "wp-config.php");
            if (File.Exists(wpConfig) && db != null && engine is { IsMySqlFamily: true })
            {
                File.WriteAllText(wpConfig, WordPressConfig(File.ReadAllText(wpConfig), db, engine.Password, engine.Port, newUrl));
                if (!manifest.Url.Equals(newUrl, StringComparison.OrdinalIgnoreCase))
                    UpdateWordPressUrls(c, engine, db, TablePrefix(File.ReadAllText(wpConfig)), manifest.Url, newUrl, devPath, log);
                log(L.T($"Importar: wp-config.php apunta a tu {engine.Title}."));
            }
            var env = Path.Combine(dir, ".env");
            if (File.Exists(env) && File.Exists(Path.Combine(dir, "artisan")) && db != null && engine != null)
            {
                var text = File.ReadAllText(env);
                File.WriteAllText(env, GitProjects.LaravelEnv(text, c, db, newUrl, LaravelConnection(engine, text), engine.Port, engine.User, engine.Password));
                log(L.T($"Importar: .env apunta a tu {engine.Title} y a Mailpit."));
            }
            await GitProjects.InstallDependencies(c, dir, devPath + ";" + Environment.GetEnvironmentVariable("PATH"), log);
        }
        log(L.T($"Sitio importado: {newUrl}"));
        return dir;
    }

    /// <summary>
    /// DB_CONNECTION para Laravel. Con MariaDB se respeta el del proyecto: "mariadb" solo existe desde Laravel 11
    /// y "mysql" también funciona con MariaDB.
    /// </summary>
    internal static string LaravelConnection(SiteDb engine, string env) => engine.Id switch
    {
        SiteDb.PostgresId => "pgsql",
        SiteDb.MariaDbId when Regex.IsMatch(env, @"(?m)^\s*DB_CONNECTION\s*=\s*mariadb\s*$") => "mariadb",
        _ => "mysql",
    };

    /// <summary>wp-config.php con la base de datos y el usuario root de Servix.</summary>
    internal static string WordPressConfig(string text, string db, string password, int port, string? url = null)
    {
        string Set(string t, string key, string value) => Regex.Replace(t,
            $@"define\(\s*(['""]){key}\1\s*,\s*(['""]).*?\2\s*\)",
            _ => $"define( '{key}', '{value.Replace("\\", "\\\\").Replace("'", "\\'")}' )");
        text = Set(text, "DB_NAME", db);
        text = Set(text, "DB_USER", "root");
        text = Set(text, "DB_PASSWORD", password);
        text = Set(text, "DB_HOST", $"127.0.0.1:{port}");
        // Si el sitio fija su dirección en wp-config.php, tiene prioridad sobre la base de datos: también se cambia.
        if (url != null)
            foreach (var key in new[] { "WP_HOME", "WP_SITEURL" })
                if (Regex.IsMatch(text, $@"define\(\s*(['""]){key}\1")) text = Set(text, key, url);
        return text;
    }

    internal static string TablePrefix(string wpConfig) =>
        Regex.Match(wpConfig, @"\$table_prefix\s*=\s*['""]([A-Za-z0-9_]+)['""]") is { Success: true } m ? m.Groups[1].Value : "wp_";

    /// <summary>
    /// WordPress guarda su dirección en muchas tablas (opciones, metadatos de ACF, Polylang...), a veces en datos
    /// serializados de PHP, que guardan la longitud de cada texto: un REPLACE de SQL los rompería. Se hace con un
    /// script PHP que los deserializa, reemplaza y vuelve a serializar (como "wp search-replace").
    /// Si no hay PHP, se cambian al menos siteurl, home y el contenido de las entradas con SQL.
    /// </summary>
    private static void UpdateWordPressUrls(Config c, SiteDb m, string db, string prefix, string oldUrl, string newUrl,
        string devPath, Action<string> log)
    {
        var oldHost = Regex.Replace(oldUrl, "^https?://", "").TrimEnd('/');
        var newHost = Regex.Replace(newUrl, "^https?://", "").TrimEnd('/');
        var scheme = newUrl.StartsWith("https") ? "https" : "http";
        var php = devPath.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(d => Path.Combine(d, "php.exe")).FirstOrDefault(File.Exists);
        if (php == null && Versions.Resolve(c.BinRoot, "php", c.PhpVersion) is string pd && File.Exists(Path.Combine(pd, "php.exe")))
            php = Path.Combine(pd, "php.exe");
        if (php != null)
        {
            var script = Path.Combine(Paths.Tmp, "search-replace-" + Guid.NewGuid().ToString("N")[..8] + ".php");
            Directory.CreateDirectory(Paths.Tmp);
            File.WriteAllText(script, SearchReplacePhp);
            try
            {
                var env = new Dictionary<string, string>
                {
                    ["SVX_PORT"] = m.Port.ToString(), ["SVX_PASS"] = m.Password, ["SVX_DB"] = db,
                    ["SVX_FROM"] = oldHost, ["SVX_TO"] = newHost, ["SVX_SCHEME"] = scheme,
                };
                var (code, output) = Proc.Run(php, $"-d display_errors=stderr \"{script}\"", 10 * 60 * 1000, env);
                if (code == 0)
                {
                    log(L.T($"Importar: WordPress ahora usa {newUrl} (antes {oldHost}; {output.Trim()} cambios)."));
                    return;
                }
                log(L.T($"Importar: el cambio de dirección con PHP falló ({output.Trim()}); se hace el básico."));
            }
            finally { try { File.Delete(script); } catch { } }
        }

        static string Q(string s) => s.Replace("\\", "\\\\").Replace("'", "\\'");
        var sql = $"UPDATE `{prefix}options` SET option_value = '{Q(newUrl)}' WHERE option_name IN ('siteurl', 'home'); " +
                  $"UPDATE `{prefix}posts` SET post_content = REPLACE(REPLACE(post_content, 'https://{Q(oldHost)}', '{Q(newUrl)}'), 'http://{Q(oldHost)}', '{Q(newUrl)}'); " +
                  $"UPDATE `{prefix}posts` SET guid = REPLACE(REPLACE(guid, 'https://{Q(oldHost)}', '{Q(newUrl)}'), 'http://{Q(oldHost)}', '{Q(newUrl)}');";
        var file = Path.Combine(Paths.Tmp, "wpurl-" + Guid.NewGuid().ToString("N")[..8] + ".sql");
        File.WriteAllText(file, sql);
        try
        {
            var (code, output) = m.Load(db, file);
            log(code == 0 ? L.T($"Importar: WordPress ahora usa {newUrl} (antes {oldHost}).")
                          : L.T($"Importar: no se pudo cambiar la dirección de WordPress: {output.Trim()}"));
        }
        finally { try { File.Delete(file); } catch { } }
    }

    /// <summary>
    /// Reemplaza un dominio por otro en toda la base de datos respetando los datos serializados de PHP y el JSON
    /// escapado (http:\/\/). Escribe en la salida el número de filas cambiadas.
    /// </summary>
    internal const string SearchReplacePhp = """
        <?php
        // Generado por Servix (Importar sitio): cambia el dominio del sitio en toda la base de datos.
        mysqli_report(MYSQLI_REPORT_ERROR | MYSQLI_REPORT_STRICT);
        $db = new mysqli('127.0.0.1', 'root', getenv('SVX_PASS'), getenv('SVX_DB'), (int)getenv('SVX_PORT'));
        $db->set_charset('utf8mb4');
        $from = getenv('SVX_FROM'); $to = getenv('SVX_TO'); $scheme = getenv('SVX_SCHEME');
        $pairs = [
            'https://' . $from => $scheme . '://' . $to, 'http://' . $from => $scheme . '://' . $to,
            'https:\/\/' . $from => $scheme . ':\/\/' . $to, 'http:\/\/' . $from => $scheme . ':\/\/' . $to,
            '//' . $from => '//' . $to, $from => $to,
        ];
        function svx_replace($value, $pairs) {
            if (is_string($value)) {
                $u = @unserialize($value, ['allowed_classes' => false]);
                if ($u !== false || $value === 'b:0;') {
                    if (is_array($u) || is_object($u)) return serialize(svx_walk($u, $pairs));
                    if (is_string($u)) return serialize(svx_replace($u, $pairs));
                }
                return strtr($value, $pairs);
            }
            return $value;
        }
        function svx_walk($data, $pairs) {
            if (is_array($data)) { foreach ($data as $k => $v) $data[$k] = is_string($v) ? svx_replace($v, $pairs) : svx_walk($v, $pairs); return $data; }
            if (is_object($data)) { foreach (get_object_vars($data) as $k => $v) $data->$k = is_string($v) ? svx_replace($v, $pairs) : svx_walk($v, $pairs); return $data; }
            return $data;
        }
        $changed = 0;
        foreach ($db->query('SHOW TABLES')->fetch_all() as [$table]) {
            $cols = $db->query("SHOW COLUMNS FROM `$table`")->fetch_all(MYSQLI_ASSOC);
            $pk = array_column(array_filter($cols, fn($c) => $c['Key'] === 'PRI'), 'Field');
            $text = array_column(array_filter($cols, fn($c) => preg_match('/char|text|blob|json/i', $c['Type'])), 'Field');
            if (!$pk || !$text) continue;
            $like = "'%" . $db->real_escape_string($from) . "%'";
            $where = implode(' OR ', array_map(fn($c) => "`$c` LIKE $like", $text));
            $rows = $db->query("SELECT * FROM `$table` WHERE $where");
            while ($row = $rows->fetch_assoc()) {
                $set = [];
                foreach ($text as $c) {
                    if ($row[$c] === null || strpos($row[$c], $from) === false) continue;
                    $new = svx_replace($row[$c], $pairs);
                    if ($new !== $row[$c]) $set[] = "`$c` = '" . $db->real_escape_string($new) . "'";
                }
                if (!$set) continue;
                $key = implode(' AND ', array_map(fn($k) => "`$k` = '" . $db->real_escape_string($row[$k]) . "'", $pk));
                $db->query("UPDATE `$table` SET " . implode(', ', $set) . " WHERE $key");
                $changed++;
            }
        }
        echo $changed;
        """;
}
