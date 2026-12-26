using System.Diagnostics;
using System.IO.Compression;

namespace Servix;

/// <summary>
/// Copias de seguridad de bases de datos (MySQL, MariaDB y PostgreSQL): un .zip por copia en backups\&lt;motor&gt;,
/// con un .sql por base de datos. Se hacen solas cada N horas mientras el servicio está encendido y se guardan las últimas M.
/// </summary>
public sealed class DbBackup
{
    private static readonly string[] MySqlSystemDbs = ["information_schema", "performance_schema", "mysql", "sys"];
    private static readonly HashSet<string> Running = [];

    /// <summary>Nombre visible ("MySQL", "MariaDB", "PostgreSQL").</summary>
    public string Title { get; }
    public string Dir { get; }
    public Service Service { get; }
    private readonly Func<List<string>> _databases;
    private readonly Func<string, string, (int Code, string Output)> _dump;
    private readonly Func<string, (int Code, string Output)> _import;

    private DbBackup(string title, string folder, Service service, Func<List<string>> databases,
        Func<string, string, (int, string)> dump, Func<string, (int, string)> import)
    {
        Title = title;
        Dir = Path.Combine(Paths.Root, "backups", folder);
        Service = service;
        _databases = databases;
        _dump = dump;
        _import = import;
    }

    // ───────────── Motores ─────────────

    internal static string MySqlAuth(string password, int port) =>
        $"-u root{(string.IsNullOrEmpty(password) ? "" : $" --password=\"{password}\"")} -h 127.0.0.1 -P {port}";

    /// <summary>
    /// Ejecuta un cliente y devuelve solo su salida normal: los avisos van aparte (MySQL avisa de la contraseña
    /// en la línea de comandos y MariaDB 11+ del inicio de sesión sin contraseña) y no deben leerse como datos.
    /// </summary>
    internal static (int Code, string Output, string Errors) Query(string exe, string args, IDictionary<string, string>? env = null)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        if (env != null) foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(60_000)) { try { p.Kill(true); } catch { } return (-1, "", L.T("Tiempo de espera agotado")); }
        return (p.ExitCode, output, err.Result);
    }

    private static List<string> MySqlDatabases(string client, string auth)
    {
        var (code, output, errors) = Query(client, $"{auth} -N -B -e \"SHOW DATABASES\"");
        if (code != 0) throw new InvalidOperationException((errors + output).Trim());
        return Lines(output).Where(d => !MySqlSystemDbs.Contains(d, StringComparer.OrdinalIgnoreCase) && !d.StartsWith("mysql:", StringComparison.Ordinal)).ToList();
    }

    private static (int, string) MySqlDump(string dump, string auth, string db, string file) =>
        Proc.Run(dump, $"{auth} --single-transaction --routines --events --triggers --default-character-set=utf8mb4 " +
                       $"--databases \"{db}\" --result-file=\"{file}\"", timeoutMs: 30 * 60 * 1000);

    public static DbBackup MySql(Config c, MySqlService m)
    {
        string Bin(string exe) => Path.Combine(m.Dir ?? "", "bin", exe);
        string Auth() => MySqlAuth(c.MySqlRootPassword, m.Port);
        return new DbBackup("MySQL", "mysql", m,
            () => MySqlDatabases(Bin("mysql.exe"), Auth()),
            (db, file) => MySqlDump(Bin("mysqldump.exe"), Auth(), db, file),
            sql => Import(Bin("mysql.exe"), $"{Auth()} --default-character-set=utf8mb4", sql));
    }

    public static DbBackup MariaDb(Config c, MariaDbService m)
    {
        // MariaDB 11 renombró las herramientas (mariadb.exe, mariadb-dump.exe); las antiguas tienen los nombres de MySQL.
        string Bin(string mariadb, string mysql) =>
            File.Exists(Path.Combine(m.Dir ?? "", "bin", mariadb)) ? Path.Combine(m.Dir!, "bin", mariadb) : Path.Combine(m.Dir ?? "", "bin", mysql);
        string Auth() => MySqlAuth("", m.Port);
        return new DbBackup("MariaDB", "mariadb", m,
            () => MySqlDatabases(Bin("mariadb.exe", "mysql.exe"), Auth()),
            (db, file) => MySqlDump(Bin("mariadb-dump.exe", "mysqldump.exe"), Auth(), db, file),
            sql => Import(Bin("mariadb.exe", "mysql.exe"), $"{Auth()} --default-character-set=utf8mb4", sql));
    }

    public static DbBackup Postgres(Config c, PostgresService p)
    {
        string Bin(string exe) => Path.Combine(p.Dir ?? "", "bin", exe);
        string Auth() => $"-h 127.0.0.1 -p {p.Port} -U postgres";
        var env = new Dictionary<string, string> { ["PGCLIENTENCODING"] = "UTF8" };
        return new DbBackup("PostgreSQL", "postgresql", p,
            () =>
            {
                var (code, output, errors) = Query(Bin("psql.exe"),
                    $"{Auth()} -d postgres -At -c \"SELECT datname FROM pg_database WHERE NOT datistemplate AND datname <> 'postgres' ORDER BY 1\"", env);
                if (code != 0) throw new InvalidOperationException((errors + output).Trim());
                return Lines(output).ToList();
            },
            // --create --clean: el .sql borra y vuelve a crear la base de datos al restaurarlo.
            (db, file) => Proc.Run(Bin("pg_dump.exe"), $"{Auth()} --create --clean --if-exists --encoding=UTF8 -f \"{file}\" \"{db}\"",
                30 * 60 * 1000, env),
            sql => Import(Bin("psql.exe"), $"{Auth()} -d postgres -q -v ON_ERROR_STOP=1", sql, env));
    }

    private static IEnumerable<string> Lines(string s) =>
        s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // ───────────── Copias ─────────────

    public FileInfo[] List() =>
        Directory.Exists(Dir)
            ? new DirectoryInfo(Dir).GetFiles("*.zip").OrderByDescending(f => f.LastWriteTime).ToArray()
            : [];

    public bool IsDue(Config c) =>
        c.MySqlBackupEnabled && (List().FirstOrDefault() is not FileInfo last
            || DateTime.Now - last.LastWriteTime >= TimeSpan.FromHours(Math.Max(1, c.MySqlBackupHours)));

    /// <summary>Hace una copia ahora. Devuelve la ruta del .zip o null si no se hizo.</summary>
    public async Task<string?> RunAsync(Config c, Action<string> log)
    {
        if (!Service.IsRunning) { log(L.T($"Copia de {Title}: {Title} no está en ejecución.")); return null; }
        lock (Running) if (!Running.Add(Title)) return null; // ya hay una copia en curso
        var work = Path.Combine(Paths.Tmp, "backup-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            return await Task.Run(() =>
            {
                var dbs = _databases();
                if (dbs.Count == 0) { log(L.T($"Copia de {Title}: no hay bases de datos que copiar.")); return null; }
                Directory.CreateDirectory(work);
                var failed = new List<string>();
                foreach (var db in dbs)
                {
                    var (code, output) = _dump(db, Path.Combine(work, db + ".sql"));
                    if (code != 0) { failed.Add(db); log(L.T($"Copia de {Title}: error en '{db}': {output.Trim()}")); }
                }

                Directory.CreateDirectory(Dir);
                var zip = Path.Combine(Dir, DateTime.Now.ToString("yyyy-MM-dd_HH-mm") + ".zip");
                if (File.Exists(zip)) File.Delete(zip);
                ZipFile.CreateFromDirectory(work, zip, CompressionLevel.Optimal, includeBaseDirectory: false);
                Prune(c.MySqlBackupKeep);
                var size = new FileInfo(zip).Length / 1048576.0;
                log(L.T($"Copia de {Title} guardada: {Path.GetFileName(zip)} ({dbs.Count - failed.Count} bases de datos, {size:0.0} MB)."));
                return zip;
            });
        }
        catch (Exception ex)
        {
            log(L.T($"Copia de {Title}: no se pudo completar: {ex.Message}"));
            return null;
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { /* temporal */ }
            lock (Running) Running.Remove(Title);
        }
    }

    /// <summary>Borra las copias más antiguas y deja solo las últimas "keep".</summary>
    public void Prune(int keep)
    {
        foreach (var old in List().Skip(Math.Max(1, keep)))
            try { old.Delete(); } catch { /* en uso: se intentará la próxima vez */ }
    }

    /// <summary>Nombres de las bases de datos guardadas en una copia.</summary>
    public static string[] Contents(string zip)
    {
        using var a = ZipFile.OpenRead(zip);
        return a.Entries.Where(e => e.Name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .Select(e => Path.GetFileNameWithoutExtension(e.Name)).ToArray();
    }

    /// <summary>Restaura todas las bases de datos de una copia (reemplaza su contenido).</summary>
    public async Task<bool> RestoreAsync(string zip, Action<string> log)
    {
        if (!Service.IsRunning) { log(L.T($"Copia de {Title}: {Title} no está en ejecución.")); return false; }
        var work = Path.Combine(Paths.Tmp, "restore-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            return await Task.Run(() =>
            {
                ZipFile.ExtractToDirectory(zip, work);
                bool ok = true;
                foreach (var sql in Directory.GetFiles(work, "*.sql"))
                {
                    var db = Path.GetFileNameWithoutExtension(sql);
                    log(L.T($"Restaurando '{db}'..."));
                    var (code, output) = _import(sql);
                    if (code != 0) { ok = false; log(L.T($"No se pudo restaurar '{db}': {output.Trim()}")); }
                }
                log(ok ? L.T($"Copia {Path.GetFileName(zip)} restaurada.") : L.T("La restauración terminó con errores (revisa arriba)."));
                return ok;
            });
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { /* temporal */ }
        }
    }

    /// <summary>Ejecuta un .sql pasándolo por la entrada estándar del cliente (admite rutas con espacios).</summary>
    internal static (int Code, string Output) Import(string client, string args, string sqlFile, IDictionary<string, string>? env = null)
    {
        var psi = new ProcessStartInfo(client, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true,
        };
        if (env != null) foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var outp = p.StandardOutput.ReadToEndAsync();
        using (var input = File.OpenRead(sqlFile)) input.CopyTo(p.StandardInput.BaseStream);
        p.StandardInput.Close();
        p.WaitForExit();
        return (p.ExitCode, err.Result + outp.Result);
    }
}
