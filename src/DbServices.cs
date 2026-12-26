namespace Servix;

// ───────────────────────────── MariaDB ─────────────────────────────
/// <summary>MariaDB con su propia carpeta de datos y su propio puerto (3307 por defecto: el 3306 es de MySQL).</summary>
public class MariaDbService(Config cfg) : Service(cfg)
{
    public override string Name => "MariaDB";
    protected override string[] Processes => ["mariadbd", "mysqld"];
    public override bool Enabled => Cfg.MariaDbEnabled;
    public string? Dir => Versions.Resolve(Cfg.BinRoot, "mariadb", Cfg.MariaDbVersion, d => Server(d) != null);
    public override string Version => Dir == null ? L.T("(no encontrado)") : Versions.Number(Path.GetFileName(Dir));
    public override int Port => Cfg.MariaDbPort;
    public static string DataDir => Path.Combine(Paths.Root, "data", "mariadb");
    private static string Ini => Path.Combine(Paths.Etc, "mariadb", "my.ini");

    private static string? Server(string dir) =>
        new[] { "mariadbd.exe", "mysqld.exe" }.Select(f => Path.Combine(dir, "bin", f)).FirstOrDefault(File.Exists);

    private static string Tool(string dir, string mariadb, string mysql) =>
        File.Exists(Path.Combine(dir, "bin", mariadb)) ? Path.Combine(dir, "bin", mariadb) : Path.Combine(dir, "bin", mysql);

    public override async Task StartAsync(Action<string> log)
    {
        if (IsRunning) return;
        if (Dir == null) { log(L.T("MariaDB: no se encontró en bin\\mariadb (instálalo con Quick add).")); return; }
        if (PortBusy(log)) return;

        if (!Directory.Exists(Path.Combine(DataDir, "mysql")))
        {
            log(L.T($"MariaDB: creando base de datos nueva en {DataDir} (root sin contraseña)..."));
            Directory.CreateDirectory(DataDir);
            var install = Tool(Dir, "mariadb-install-db.exe", "mysql_install_db.exe");
            var init = Proc.Run(install, $"--datadir=\"{DataDir}\" --port={Port}", 180000);
            if (init.Code != 0) { log(L.T("MariaDB: no se pudo inicializar:\r\n") + init.Output); return; }
        }
        WriteIni();
        Proc.StartHidden(Server(Dir)!, $"--defaults-file=\"{Ini}\"");
        if (await Net.WaitAsync(Port, true, 30000))
            log(L.T($"MariaDB {Version} iniciado en el puerto {Port}."));
        else
            log(L.T($"MariaDB no respondió. Revisa {Path.Combine(Paths.Logs, "mariadb_error.log")}"));
    }

    public override async Task StopAsync(Action<string> log)
    {
        if (Dir != null && IsRunning)
            Proc.Run(Tool(Dir, "mariadb-admin.exe", "mysqladmin.exe"), $"-u root --host=127.0.0.1 --port={Port} shutdown", 20000);
        if (!await Net.WaitAsync(Port, false, 20000))
        {
            Proc.KillUnder("mariadbd", Path.Combine(Cfg.BinRoot, "mariadb"));
            Proc.KillUnder("mysqld", Path.Combine(Cfg.BinRoot, "mariadb"));
            await Net.WaitAsync(Port, false, 10000);
        }
        log(IsRunning ? L.T($"MariaDB: el puerto {Port} sigue ocupado.") : L.T("MariaDB detenido."));
    }

    private void WriteIni()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Ini)!);
        Directory.CreateDirectory(Paths.Logs);
        File.WriteAllText(Ini, $"""
            # Generado por Servix
            [client]
            port={Port}

            [mysqld]
            basedir="{Paths.Fwd(Dir!)}"
            datadir="{Paths.Fwd(DataDir)}"
            port={Port}
            bind-address=127.0.0.1
            character-set-server=utf8mb4
            collation-server=utf8mb4_unicode_ci
            log-error="{Paths.Fwd(Path.Combine(Paths.Logs, "mariadb_error.log"))}"
            max_allowed_packet=256M

            """);
    }
}

// ───────────────────────────── PostgreSQL ─────────────────────────────
/// <summary>
/// PostgreSQL con datos por versión principal (data\postgresql-17...) y puerto 5433 por defecto,
/// para no chocar con un PostgreSQL instalado en Windows. Usuario: postgres, sin contraseña (solo local).
/// </summary>
public class PostgresService(Config cfg) : Service(cfg)
{
    public override string Name => "PostgreSQL";
    protected override string[] Processes => ["postgres"];
    public override bool Enabled => Cfg.PostgresEnabled;
    public string? Dir => Versions.Resolve(Cfg.BinRoot, "postgresql", Cfg.PostgresVersion,
        d => File.Exists(Path.Combine(d, "bin", "postgres.exe")));
    public override string Version => Dir == null ? L.T("(no encontrado)") : Versions.Number(Path.GetFileName(Dir));
    public override int Port => Cfg.PostgresPort;
    private string Bin(string exe) => Path.Combine(Dir!, "bin", exe);

    /// <summary>Los datos de PostgreSQL no sirven entre versiones principales: una carpeta por versión.</summary>
    public string DataDir => Path.Combine(Paths.Root, "data", "postgresql-" + Version.Split('.')[0]);

    public override async Task StartAsync(Action<string> log)
    {
        if (IsRunning) return;
        if (Dir == null) { log(L.T("PostgreSQL: no se encontró en bin\\postgresql (instálalo con Quick add).")); return; }
        if (PortBusy(log)) return;

        if (!File.Exists(Path.Combine(DataDir, "PG_VERSION")))
        {
            log(L.T($"PostgreSQL: creando base de datos nueva en {DataDir} (usuario postgres, sin contraseña)..."));
            var init = Proc.Run(Bin("initdb.exe"), $"-D \"{DataDir}\" -U postgres -A trust -E UTF8 --locale=C", 180000);
            if (init.Code != 0) { log(L.T("PostgreSQL: no se pudo inicializar:\r\n") + init.Output); return; }
        }
        Directory.CreateDirectory(Paths.Logs);
        var options = $"-p {Port} -c listen_addresses=127.0.0.1";
        if (Proc.IsElevated())
            // postgres.exe se niega a correr como administrador; pg_ctl lo lanza con permisos reducidos.
            // StartHidden no hereda la salida, así que pg_ctl no deja colgado al que lo llama.
            Proc.StartHidden(Bin("pg_ctl.exe"),
                $"start -D \"{DataDir}\" -l \"{Path.Combine(Paths.Logs, "postgresql.log")}\" -o \"{options}\"");
        else
            // Se lanza postgres.exe directamente (como mysqld): pg_ctl dejaría la salida colgada del proceso que lo llama.
            Proc.StartHidden(Bin("postgres.exe"),
                $"-D \"{DataDir}\" {options} -c logging_collector=on " +
                $"-c log_directory=\"{Paths.Fwd(Paths.Logs)}\" -c log_filename=postgresql.log");
        if (await Net.WaitAsync(Port, true, 30000))
            log(L.T($"PostgreSQL {Version} iniciado en el puerto {Port} (usuario postgres)."));
        else
            log(L.T($"PostgreSQL no respondió. Revisa {Path.Combine(Paths.Logs, "postgresql.log")}"));
    }

    public override async Task StopAsync(Action<string> log)
    {
        if (Dir != null && IsRunning) Proc.Run(Bin("pg_ctl.exe"), $"-D \"{DataDir}\" stop -m fast -w", 30000);
        if (!await Net.WaitAsync(Port, false, 20000))
        {
            Proc.KillUnder("postgres", Path.Combine(Cfg.BinRoot, "postgresql"));
            await Net.WaitAsync(Port, false, 10000);
        }
        log(IsRunning ? L.T($"PostgreSQL: el puerto {Port} sigue ocupado.") : L.T("PostgreSQL detenido."));
    }

    public bool CreateDatabase(string name, Action<string> log)
    {
        if (Dir == null || !IsRunning) { log(L.T("PostgreSQL no está en ejecución.")); return false; }
        var (code, output) = Proc.Run(Bin("createdb.exe"), $"-h 127.0.0.1 -p {Port} -U postgres -E UTF8 \"{name}\"");
        log(code == 0 ? L.T($"Base de datos '{name}' creada en PostgreSQL.") : L.T($"No se pudo crear la base de datos '{name}': {output}"));
        return code == 0;
    }
}

// ───────────────────────────── MongoDB ─────────────────────────────
public class MongoService(Config cfg) : Service(cfg)
{
    public override string Name => "MongoDB";
    protected override string[] Processes => ["mongod"];
    public override bool Enabled => Cfg.MongoEnabled;
    public string? Dir => Versions.Resolve(Cfg.BinRoot, "mongodb", Cfg.MongoVersion,
        d => File.Exists(Path.Combine(d, "bin", "mongod.exe")));
    public override string Version => Dir == null ? L.T("(no encontrado)") : Versions.Number(Path.GetFileName(Dir));
    public override int Port => Cfg.MongoPort;
    public static string DataDir => Path.Combine(Paths.Root, "data", "mongodb");

    public override async Task StartAsync(Action<string> log)
    {
        if (IsRunning) return;
        if (Dir == null) { log(L.T("MongoDB: no se encontró en bin\\mongodb (instálalo con Quick add).")); return; }
        if (PortBusy(log)) return;
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(Paths.Logs);
        Proc.StartHidden(Path.Combine(Dir, "bin", "mongod.exe"),
            $"--dbpath \"{DataDir}\" --port {Port} --bind_ip 127.0.0.1 " +
            $"--logpath \"{Path.Combine(Paths.Logs, "mongodb.log")}\" --logappend");
        if (await Net.WaitAsync(Port, true, 30000))
            log(L.T($"MongoDB {Version} iniciado en el puerto {Port}."));
        else
            log(L.T($"MongoDB no respondió. Revisa {Path.Combine(Paths.Logs, "mongodb.log")}"));
    }

    public override async Task StopAsync(Action<string> log)
    {
        // mongod guarda todo en su diario (journal): cerrarlo así es seguro.
        if (IsRunning) Proc.KillUnder("mongod", Path.Combine(Cfg.BinRoot, "mongodb"));
        await Net.WaitAsync(Port, false, 15000);
        log(IsRunning ? L.T($"MongoDB: el puerto {Port} sigue ocupado.") : L.T("MongoDB detenido."));
    }
}
