using System.Text.RegularExpressions;

namespace Servix;

/// <summary>Servicios de base de datos que puede usar un sitio al exportarlo o importarlo.</summary>
public sealed record SiteDbServices(MySqlService MySql, MariaDbService MariaDb, PostgresService Postgres);

/// <summary>
/// Un motor de base de datos visto desde Exportar/Importar sitio: saber si existe una base, volcar solo sus tablas
/// (para cargarlas luego en una base con otro nombre), crearla y cargarla.
/// </summary>
public sealed class SiteDb
{
    public const string MySqlId = "mysql", MariaDbId = "mariadb", PostgresId = "postgres";

    public string Id { get; }
    public string Title { get; }
    public Service Service { get; }
    public bool Installed { get; }
    public string User { get; }
    public string Password { get; }
    /// <summary>Paquete de Quick add que lo instala.</summary>
    public string QuickAddId { get; }
    public int Port => Service.Port;
    public bool IsMySqlFamily => Id != PostgresId;

    private readonly Func<string, bool> _exists;
    private readonly Func<string, string, (int Code, string Output)> _dump;
    private readonly Func<string, Action<string>, bool> _create;
    private readonly Func<string, string, (int Code, string Output)> _load;

    private SiteDb(string id, string title, Service service, bool installed, string user, string password, string quickAdd,
        Func<string, bool> exists, Func<string, string, (int, string)> dump, Func<string, Action<string>, bool> create,
        Func<string, string, (int, string)> load)
    {
        Id = id; Title = title; Service = service; Installed = installed; User = user; Password = password; QuickAddId = quickAdd;
        _exists = exists; _dump = dump; _create = create; _load = load;
    }

    public bool Exists(string db) => Installed && Service.IsRunning && _exists(db);
    /// <summary>Vuelca las tablas (sin CREATE DATABASE) en un .sql.</summary>
    public (int Code, string Output) Dump(string db, string file) => _dump(db, file);
    public bool Create(string db, Action<string> log) => _create(db, log);
    public (int Code, string Output) Load(string db, string file) => _load(db, file);

    public static SiteDb For(string? id, SiteDbServices s, Config c) => id switch
    {
        MariaDbId => MariaDb(s.MariaDb),
        PostgresId => Postgres(s.Postgres),
        _ => MySql(s.MySql, c), // los .zip de la v0.5.2 no guardan el motor: eran siempre MySQL
    };

    public static IEnumerable<SiteDb> All(SiteDbServices s, Config c) => [MySql(s.MySql, c), MariaDb(s.MariaDb), Postgres(s.Postgres)];

    // ───────────── MySQL y MariaDB ─────────────

    private static SiteDb MySqlFamily(string id, string title, Service service, string? dir, string password, string quickAdd,
        string client, string dumper)
    {
        string Bin(string exe) => Path.Combine(dir ?? "", "bin", exe);
        string Auth() => DbBackup.MySqlAuth(password, service.Port);
        return new SiteDb(id, title, service, dir != null && File.Exists(Bin(client)), "root", password, quickAdd,
            db =>
            {
                var (code, output, _) = DbBackup.Query(Bin(client), $"{Auth()} -N -B -e \"SHOW DATABASES LIKE '{db.Replace("'", "")}'\"");
                return code == 0 && output.Trim().Equals(db, StringComparison.OrdinalIgnoreCase);
            },
            // Sin --databases: solo las tablas, para poder cargarlas en una base con otro nombre.
            (db, file) => Proc.Run(Bin(dumper),
                $"{Auth()} --single-transaction --routines --events --triggers --default-character-set=utf8mb4 --result-file=\"{file}\" \"{db}\"",
                30 * 60 * 1000),
            (db, log) =>
            {
                var (code, output, errors) = DbBackup.Query(Bin(client),
                    $"{Auth()} -e \"CREATE DATABASE IF NOT EXISTS `{db}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;\"");
                log(code == 0 ? L.T($"Base de datos '{db}' creada en {title}.") : L.T($"No se pudo crear la base de datos '{db}': {(errors + output).Trim()}"));
                return code == 0;
            },
            (db, file) => DbBackup.Import(Bin(client), $"{Auth()} --default-character-set=utf8mb4 \"{db}\"", file));
    }

    private static SiteDb MySql(MySqlService m, Config c) =>
        MySqlFamily(MySqlId, "MySQL", m, m.Dir, c.MySqlRootPassword, "mysql", "mysql.exe", "mysqldump.exe");

    private static SiteDb MariaDb(MariaDbService m)
    {
        // MariaDB 11 renombró las herramientas (mariadb.exe, mariadb-dump.exe); las antiguas tienen los nombres de MySQL.
        var dir = m.Dir;
        string Tool(string mariadb, string mysql) =>
            dir != null && File.Exists(Path.Combine(dir, "bin", mariadb)) ? mariadb : mysql;
        return MySqlFamily(MariaDbId, "MariaDB", m, dir, "", "mariadb", Tool("mariadb.exe", "mysql.exe"), Tool("mariadb-dump.exe", "mysqldump.exe"));
    }

    // ───────────── PostgreSQL ─────────────

    private static SiteDb Postgres(PostgresService p)
    {
        var dir = p.Dir;
        string Bin(string exe) => Path.Combine(dir ?? "", "bin", exe);
        string Auth() => $"-h 127.0.0.1 -p {p.Port} -U postgres";
        var env = new Dictionary<string, string> { ["PGCLIENTENCODING"] = "UTF8" };
        return new SiteDb(PostgresId, "PostgreSQL", p, dir != null && File.Exists(Bin("psql.exe")), "postgres", "", "postgresql",
            db =>
            {
                var (code, output, _) = DbBackup.Query(Bin("psql.exe"),
                    $"{Auth()} -d postgres -At -c \"SELECT 1 FROM pg_database WHERE datname = '{db.Replace("'", "")}'\"", env);
                return code == 0 && output.Trim() == "1";
            },
            // Sin --create ni dueños ni permisos: se carga en la base nueva, con el usuario de esta PC.
            (db, file) => Proc.Run(Bin("pg_dump.exe"), $"{Auth()} --no-owner --no-privileges --encoding=UTF8 -f \"{file}\" \"{db}\"",
                30 * 60 * 1000, env),
            (db, log) => p.CreateDatabase(db, log),
            (db, file) => DbBackup.Import(Bin("psql.exe"), $"{Auth()} -d \"{db}\" -q -v ON_ERROR_STOP=1", file, env));
    }

    // ───────────── Qué base usa un proyecto ─────────────

    /// <summary>
    /// Motor y base de datos que usa el proyecto: los de wp-config.php, los del .env de Laravel o, si no dice nada,
    /// una base con el nombre del sitio en algún motor encendido. Null si no usa ninguna (o usa SQLite, que va en los archivos).
    /// </summary>
    /// <param name="exists">¿Existe esa base (motor, nombre)? Solo se usa para buscar por el nombre del sitio.</param>
    public static (string Engine, string Database, bool FromConfig)? Detect(string folder, string siteName, Config c,
        Func<string, string, bool> exists)
    {
        // El puerto distingue MySQL de MariaDB, que hablan el mismo protocolo.
        string ByPort(string? port) =>
            int.TryParse(port, out var n) && n == c.MariaDbPort && n != c.MySqlPort ? MariaDbId : MySqlId;

        var wp = Path.Combine(folder, "wp-config.php");
        if (File.Exists(wp))
        {
            var text = File.ReadAllText(wp);
            if (Regex.Match(text, @"define\(\s*['""]DB_NAME['""]\s*,\s*['""]([^'""]+)['""]") is { Success: true } m)
            {
                var host = Regex.Match(text, @"define\(\s*['""]DB_HOST['""]\s*,\s*['""][^'""]*?:(\d+)['""]");
                return (ByPort(host.Success ? host.Groups[1].Value : null), m.Groups[1].Value, true);
            }
        }

        var envFile = Path.Combine(folder, ".env");
        if (File.Exists(envFile))
        {
            var env = File.ReadAllText(envFile);
            string? Value(string key) =>
                Regex.Match(env, $@"(?m)^\s*{key}\s*=\s*[""']?([^""'\r\n#]*?)[""']?\s*$") is { Success: true } v ? v.Groups[1].Value.Trim() : null;
            var connection = Value("DB_CONNECTION")?.ToLowerInvariant();
            var database = Value("DB_DATABASE");
            if (connection == "sqlite") return null; // la base es un archivo del proyecto
            if (!string.IsNullOrEmpty(database))
            {
                var engine = connection switch
                {
                    "pgsql" or "postgres" or "postgresql" => PostgresId,
                    "mariadb" => MariaDbId,
                    _ => ByPort(Value("DB_PORT")),
                };
                return (engine, database, true);
            }
        }

        foreach (var engine in new[] { MySqlId, MariaDbId, PostgresId })
            foreach (var candidate in new[] { siteName, siteName.Replace('-', '_') }.Distinct())
                if (exists(engine, candidate)) return (engine, candidate, false);
        return null;
    }
}
