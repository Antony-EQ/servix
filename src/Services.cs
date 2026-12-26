namespace Servix;

public abstract class Service(Config cfg)
{
    protected Config Cfg { get; } = cfg;
    public abstract string Name { get; }
    public abstract string Version { get; }
    public abstract int Port { get; }
    public virtual string PortText => Port.ToString();
    /// <summary>
    /// Programas propios del servicio (sin .exe). Está encendido si el puerto lo tiene uno de ellos: si otro programa
    /// ocupa el puerto (IIS, XAMPP, Skype...), no se da por encendido y al iniciarlo se avisa de quién lo usa.
    /// </summary>
    protected abstract string[] Processes { get; }
    public bool IsRunning => Net.IsListeningBy(Port, Processes);
    /// <summary>Si está deshabilitado en Preferencias, no se muestra ni se inicia.</summary>
    public abstract bool Enabled { get; }

    public abstract Task StartAsync(Action<string> log);
    public abstract Task StopAsync(Action<string> log);

    protected bool PortBusy(Action<string> log)
    {
        if (!Net.IsListening(Port)) return false;
        log(Proc.PortOwner(Port) is string owner
            ? L.T($"{Name}: el puerto {Port} ya está en uso por {owner}.")
            : L.T($"{Name}: el puerto {Port} ya está en uso por otro programa."));
        return true;
    }
}

/// <summary>Enciende o apaga varios servicios a la vez.</summary>
public static class ServiceGroup
{
    /// <summary>
    /// Apache y Nginx comparten php.ini, archivo hosts y certificado SSL: se encienden uno tras otro.
    /// El resto (bases de datos, Mailpit, cachés) arranca en paralelo con ellos. Si uno falla, los demás siguen.
    /// </summary>
    public static Task StartAsync(IEnumerable<Service> services, Action<string> log)
    {
        var list = services.ToList();
        var web = list.Where(s => s is ApacheService or NginxService).ToList();
        var tasks = list.Except(web).Select(s => Task.Run(() => Safe(s, s.StartAsync, log))).ToList();
        if (web.Count > 0)
            tasks.Add(Task.Run(async () => { foreach (var w in web) await Safe(w, w.StartAsync, log); }));
        return Task.WhenAll(tasks);
    }

    public static Task StopAsync(IEnumerable<Service> services, Action<string> log) =>
        Task.WhenAll(services.Where(s => s.IsRunning).Select(s => Task.Run(() => Safe(s, s.StopAsync, log))));

    private static async Task Safe(Service s, Func<Action<string>, Task> op, Action<string> log)
    {
        try { await op(log); }
        catch (Exception ex) { log($"{s.Name}: {ex.Message}"); }
    }
}

// ───────────────────────────── Apache + PHP ─────────────────────────────
public class ApacheService(Config cfg) : Service(cfg)
{
    public override string Name => L.T("Apache");
    protected override string[] Processes => ["httpd"];
    public override bool Enabled => Cfg.ApacheEnabled;
    public string? Dir => Versions.Resolve(Cfg.BinRoot, "apache", Cfg.ApacheVersion,
        d => File.Exists(Path.Combine(d, "bin", "httpd.exe")));
    public string? PhpDir => Versions.Resolve(Cfg.BinRoot, "php", Cfg.PhpVersion, Versions.IsApachePhp);
    public override string Version => Dir == null ? L.T("(no encontrado)") : Versions.Number(Path.GetFileName(Dir));
    public override int Port => Cfg.ApachePort;
    public override string PortText => Cfg.SslEnabled ? $"{Cfg.ApachePort} · {Cfg.ApacheSslPort}" : Cfg.ApachePort.ToString();

    public List<Site> Sites { get; private set; } = [];

    private Dictionary<string, string> Env() => new()
    {
        ["PATH"] = (PhpDir != null ? PhpDir + ";" : "") + Environment.GetEnvironmentVariable("PATH"),
    };

    public override async Task StartAsync(Action<string> log)
    {
        if (IsRunning) return;
        if (Dir == null) { log(L.T("Apache: no se encontró ninguna versión en bin\\apache.")); return; }
        if (PhpDir == null) { log(L.T("Apache: no se encontró PHP thread-safe (php*apache2_4.dll) en bin\\php.")); return; }
        if (PortBusy(log)) return;
        if (Cfg.SslEnabled && Net.IsListening(Cfg.ApacheSslPort))
        {
            log(Proc.PortOwner(Cfg.ApacheSslPort) is string owner
                ? L.T($"Apache: el puerto SSL {Cfg.ApacheSslPort} ya está en uso por {owner}.")
                : L.T($"Apache: el puerto SSL {Cfg.ApacheSslPort} ya está en uso por otro programa."));
            return;
        }

        if (EnsurePhpIni() is string iniMsg) log(iniMsg);
        Sites = VirtualHosts.Scan(Cfg);
        _ = HostsFile.EnsureInBackground(Sites.Select(s => s.Host).ToList(), log); // no retrasa el arranque
        if (Cfg.SslEnabled && !Ssl.IsTrusted())
            log(L.T("SSL: el certificado Servix no está instalado como confiable; el navegador mostrará una advertencia."));

        var httpd = Path.Combine(Dir, "bin", "httpd.exe");
        var test = TestConfig(log);
        if (test.Code != 0)
        {
            log(L.T("Apache: error en la configuración:\r\n") + test.Output);
            return;
        }

        if (!await PhpPools.EnsureRunning(Cfg, PhpPools.Needed(Cfg, Sites, PhpDir), log))
            log(L.T($"Apache: algunos sitios con otra versión de PHP no funcionarán. Revisa {Path.Combine(Paths.Tmp, "php_errors.log")}"));
        Proc.StartHidden(httpd, $"-f \"{Paths.ApacheConf}\"", Env());
        if (await Net.WaitAsync(Port, true, 15000))
            log(L.T($"Apache {Version} iniciado en el puerto {Port}{(Cfg.SslEnabled ? L.T($" y {Cfg.ApacheSslPort} (SSL)") : "")} ") +
                L.T($"con PHP {Versions.Number(Path.GetFileName(PhpDir))}."));
        else
            log(L.T($"Apache no respondió. Revisa {Path.Combine(Paths.Logs, "apache_error.log")}"));
    }

    public override async Task StopAsync(Action<string> log)
    {
        Proc.KillUnder("httpd", Path.Combine(Cfg.BinRoot, "apache"));
        if (!Net.IsListening(Cfg.NginxPort)) PhpPools.StopAll(Cfg); // Nginx también los usa
        if (await Net.WaitAsync(Port, false, 10000)) log(L.T("Apache detenido."));
        else log(L.T($"Apache: el puerto {Port} sigue ocupado por otro programa."));
    }

    public async Task RestartAsync(Action<string> log)
    {
        if (IsRunning) await StopAsync(log);
        await StartAsync(log);
    }

    /// <summary>Escribe httpd.conf y sitios, y ejecuta httpd -t (no inicia Apache).</summary>
    public (int Code, string Output) TestConfig(Action<string>? log = null)
    {
        EnsurePhpIni();
        if (PhpMail.Configure(Cfg, PhpDir) is string mailMsg) log?.Invoke(mailMsg);
        var sites = VirtualHosts.WriteApacheConfs(Cfg, PhpDir);
        if (Cfg.SslEnabled) Ssl.EnsureSiteCert(sites.Select(s => s.Host), log);
        WriteHttpdConf(sites);
        return Proc.Run(Path.Combine(Dir!, "bin", "httpd.exe"), $"-t -f \"{Paths.ApacheConf}\"", env: Env());
    }

    /// <summary>
    /// Si la versión de PHP elegida no tiene php.ini, copia el de otra versión
    /// (cambiando las rutas a la nueva carpeta) o usa php.ini-development.
    /// </summary>
    public string? EnsurePhpIni() => PhpDir == null ? null : EnsurePhpIni(Cfg, PhpDir);

    /// <summary>Crea el php.ini de una versión de PHP si no lo tiene (copiando el de otra versión instalada).</summary>
    public static string? EnsurePhpIni(Config cfg, string phpDir)
    {
        lock (PhpMail.IniLock) return EnsurePhpIniCore(cfg, phpDir);
    }

    private static string? EnsurePhpIniCore(Config cfg, string phpDir)
    {
        var ini = Path.Combine(phpDir, "php.ini");
        if (File.Exists(ini)) return null;

        var donor = Versions.List(cfg.BinRoot, "php")
            .Select(v => Path.Combine(cfg.BinRoot, "php", v))
            .FirstOrDefault(d => d != phpDir && File.Exists(Path.Combine(d, "php.ini")));
        if (donor != null)
        {
            var text = File.ReadAllText(Path.Combine(donor, "php.ini"))
                .Replace(Paths.Fwd(donor), Paths.Fwd(phpDir), StringComparison.OrdinalIgnoreCase)
                .Replace(donor, phpDir, StringComparison.OrdinalIgnoreCase);
            File.WriteAllText(ini, text);
            return L.T($"PHP: se creó php.ini copiando la configuración de {Path.GetFileName(donor)}.");
        }

        var dev = Path.Combine(phpDir, "php.ini-development");
        if (File.Exists(dev))
        {
            File.WriteAllText(ini, DevelopmentIni(File.ReadAllText(dev), phpDir));
            return L.T("PHP: se creó php.ini con las extensiones habituales (MySQL, PDO, mbstring, curl, gd, intl, zip...).");
        }
        return L.T("PHP: esta versión no tiene php.ini; PHP funcionará sin extensiones.");
    }

    /// <summary>Extensiones que se activan en un php.ini nuevo (las que traiga esa versión de PHP).</summary>
    internal static readonly string[] CommonExtensions =
        ["bz2", "curl", "fileinfo", "gd", "gettext", "intl", "mbstring", "exif", "mysqli", "openssl",
         "pdo_mysql", "pdo_pgsql", "pdo_sqlite", "pgsql", "sodium", "sqlite3", "xsl", "zip"];

    /// <summary>
    /// php.ini de desarrollo listo para usar: carpeta de extensiones con ruta completa (desde Apache una ruta relativa
    /// no siempre se encuentra), las extensiones habituales activadas y límites cómodos para WordPress y Laravel.
    /// </summary>
    internal static string DevelopmentIni(string text, string phpDir)
    {
        var ext = Path.Combine(phpDir, "ext");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"(?m)^\s*;?\s*extension_dir\s*=\s*""ext""\s*$",
            $"extension_dir = \"{Paths.Fwd(ext)}\"");
        foreach (var name in CommonExtensions)
        {
            // Solo si la versión trae la DLL (p. ej. PHP 8.x ya no tiene algunas, o las integra).
            if (Directory.Exists(ext) && !File.Exists(Path.Combine(ext, $"php_{name}.dll"))) continue;
            // La línea real empieza justo con ";extension=" (los ejemplos de la documentación llevan espacios tras el ";").
            // Puede llevar un comentario al final (exif: "; Must be after mbstring..."). Solo la primera.
            text = new System.Text.RegularExpressions.Regex($@"(?m)^;extension=(php_)?{name}(\.dll)?(?=\s*(;.*)?\r?$)")
                .Replace(text, $"extension={name}", 1);
        }
        foreach (var (key, value) in new[] { ("memory_limit", "512M"), ("upload_max_filesize", "128M"), ("post_max_size", "128M"), ("max_execution_time", "120") })
            text = System.Text.RegularExpressions.Regex.Replace(text, $@"(?m)^\s*{key}\s*=.*$", $"{key} = {value}");
        return text;
    }

    private string SslConf() => !Cfg.SslEnabled ? "# SSL desactivado" : $"""
        # ── SSL ──
        LoadModule ssl_module modules/mod_ssl.so
        Listen {Cfg.ApacheSslPort}
        SSLSessionCache "shmcb:{Paths.Fwd(Paths.Logs)}/ssl_scache(512000)"
        SSLProtocol all -SSLv3 -TLSv1 -TLSv1.1
        """;

    private void WriteHttpdConf(List<Site> sites)
    {
        var pools = PhpPools.Needed(Cfg, sites, PhpDir);
        string? ShareHandler(string host) =>
            sites.FirstOrDefault(s => s.Host.Equals(host, StringComparison.OrdinalIgnoreCase)) is { } site &&
            PhpPools.For(Cfg, site, PhpDir) is string own ? PhpPools.ApacheHandler(own) : null;
        Directory.CreateDirectory(Path.GetDirectoryName(Paths.ApacheConf)!);
        Directory.CreateDirectory(Paths.ApacheCustom);
        Directory.CreateDirectory(Paths.Logs);

        var dir = Paths.Fwd(Dir!);
        var php = Paths.Fwd(PhpDir!);
        var www = Paths.Fwd(Cfg.WwwRoot);
        var logs = Paths.Fwd(Paths.Logs);
        var phpDll = Paths.Fwd(Directory.GetFiles(PhpDir!, "php*apache2_4.dll")[0]);

        // OpenSSL de PHP se carga antes para evitar conflictos con el de Apache.
        var loadFiles = string.Join("\n", new[] { "libcrypto-3-x64.dll", "libssl-3-x64.dll" }
            .Where(f => File.Exists(Path.Combine(PhpDir!, f)))
            .Select(f => $"LoadFile \"{php}/{f}\""));

        File.WriteAllText(Paths.ApacheConf, $$"""
            # Generado por Servix: no lo edites, se reescribe al iniciar.
            # Pon tus configuraciones propias en etc/apache/custom/*.conf
            Define SRVROOT "{{dir}}"
            ServerRoot "{{dir}}"
            Listen {{Cfg.ApachePort}}

            LoadModule access_compat_module modules/mod_access_compat.so
            LoadModule alias_module modules/mod_alias.so
            LoadModule auth_basic_module modules/mod_auth_basic.so
            LoadModule authn_core_module modules/mod_authn_core.so
            LoadModule authn_file_module modules/mod_authn_file.so
            LoadModule authz_core_module modules/mod_authz_core.so
            LoadModule authz_groupfile_module modules/mod_authz_groupfile.so
            LoadModule authz_host_module modules/mod_authz_host.so
            LoadModule authz_user_module modules/mod_authz_user.so
            LoadModule autoindex_module modules/mod_autoindex.so
            LoadModule deflate_module modules/mod_deflate.so
            LoadModule dir_module modules/mod_dir.so
            LoadModule env_module modules/mod_env.so
            LoadModule expires_module modules/mod_expires.so
            LoadModule filter_module modules/mod_filter.so
            LoadModule headers_module modules/mod_headers.so
            LoadModule log_config_module modules/mod_log_config.so
            LoadModule mime_module modules/mod_mime.so
            LoadModule reqtimeout_module modules/mod_reqtimeout.so
            LoadModule rewrite_module modules/mod_rewrite.so
            LoadModule setenvif_module modules/mod_setenvif.so
            LoadModule socache_shmcb_module modules/mod_socache_shmcb.so
            LoadModule version_module modules/mod_version.so

            ServerName localhost:{{Cfg.ApachePort}}
            ServerAdmin admin@localhost
            DocumentRoot "{{www}}"

            <Directory />
                AllowOverride none
                Require all denied
            </Directory>
            <Directory "{{www}}">
                Options Indexes FollowSymLinks
                AllowOverride All
                Require all granted
            </Directory>
            <IfModule dir_module>
                DirectoryIndex index.php index.html index.htm
            </IfModule>
            <Files ".ht*">
                Require all denied
            </Files>

            ErrorLog "{{logs}}/apache_error.log"
            LogLevel warn
            <IfModule log_config_module>
                LogFormat "%h %l %u %t \"%r\" %>s %b" common
                CustomLog "{{logs}}/apache_access.log" common
            </IfModule>
            PidFile "{{logs}}/httpd.pid"

            <IfModule mime_module>
                TypesConfig conf/mime.types
                AddType application/x-compress .Z
                AddType application/x-gzip .gz .tgz
            </IfModule>

            AcceptFilter http none
            AcceptFilter https none
            EnableSendfile off
            EnableMMAP off

            {{SslConf()}}

            # ── PHP ──
            {{loadFiles}}
            LoadModule php_module "{{phpDll}}"
            PHPIniDir "{{php}}"
            <IfModule php_module>
                AddType application/x-httpd-php .php
            </IfModule>

            {{(pools.Count > 0 || sites.Any(s => s.ProxyPort > 0) ? "LoadModule proxy_module modules/mod_proxy.so" : "")}}
            {{(sites.Any(s => s.ProxyPort > 0) ? "LoadModule proxy_http_module modules/mod_proxy_http.so" : "")}}
            {{PhpPools.ApacheConf(Cfg, pools)}}

            IncludeOptional "{{Paths.Fwd(Paths.ApacheSites)}}/*.conf"
            IncludeOptional "{{Paths.Fwd(Paths.ApacheCustom)}}/*.conf"

            {{Share.ApacheConf(ShareHandler)}}
            {{Lan.ApacheConf(Cfg, sites, ShareHandler)}}
            """);
    }
}

// ───────────────────────────── MySQL ─────────────────────────────
public class MySqlService(Config cfg) : Service(cfg)
{
    public override string Name => L.T("MySQL");
    protected override string[] Processes => ["mysqld"];
    public override bool Enabled => Cfg.MySqlEnabled;
    public string? Dir => Versions.Resolve(Cfg.BinRoot, "mysql", Cfg.MySqlVersion,
        d => File.Exists(Path.Combine(d, "bin", "mysqld.exe")));
    public override string Version => Dir == null ? L.T("(no encontrado)") : Versions.Number(Path.GetFileName(Dir));
    public override int Port => Cfg.MySqlPort;

    public override async Task StartAsync(Action<string> log)
    {
        if (IsRunning) return;
        if (Dir == null) { log(L.T("MySQL: no se encontró ninguna versión en bin\\mysql.")); return; }
        if (PortBusy(log)) return;

        WriteIni();
        var mysqld = Path.Combine(Dir, "bin", "mysqld.exe");

        if (!Directory.Exists(Cfg.MySqlDataDir))
        {
            log(L.T($"MySQL: creando base de datos nueva en {Cfg.MySqlDataDir} (root sin contraseña)..."));
            var init = Proc.Run(mysqld, $"--defaults-file=\"{Paths.MySqlIni}\" --initialize-insecure", 180000);
            if (init.Code != 0) { log(L.T("MySQL: no se pudo inicializar:\r\n") + init.Output); return; }
        }

        Proc.StartHidden(mysqld, $"--defaults-file=\"{Paths.MySqlIni}\"");
        if (await Net.WaitAsync(Port, true, 30000))
            log(L.T($"MySQL {Version} iniciado en el puerto {Port}."));
        else
            log(L.T($"MySQL no respondió. Revisa {Path.Combine(Paths.Logs, "mysql_error.log")}"));
    }

    public override async Task StopAsync(Action<string> log)
    {
        if (Dir != null && IsRunning)
        {
            var admin = Path.Combine(Dir, "bin", "mysqladmin.exe");
            var pw = string.IsNullOrEmpty(Cfg.MySqlRootPassword) ? "" : $" --password=\"{Cfg.MySqlRootPassword}\"";
            Proc.Run(admin, $"-u root{pw} --host=127.0.0.1 --port={Port} shutdown", 20000);
        }

        if (!await Net.WaitAsync(Port, false, 20000))
        {
            // Apagado limpio falló (p. ej. contraseña distinta): se fuerza.
            Proc.KillUnder("mysqld", Path.Combine(Cfg.BinRoot, "mysql"));
            await Net.WaitAsync(Port, false, 10000);
        }
        log(IsRunning ? L.T($"MySQL: el puerto {Port} sigue ocupado por otro programa.") : L.T("MySQL detenido."));
    }

    /// <summary>Crea una base de datos utf8mb4 (MySQL debe estar en ejecución).</summary>
    public bool CreateDatabase(string name, Action<string> log)
    {
        if (Dir == null || !IsRunning) { log(L.T("MySQL no está en ejecución.")); return false; }
        var pw = string.IsNullOrEmpty(Cfg.MySqlRootPassword) ? "" : $" --password=\"{Cfg.MySqlRootPassword}\"";
        var (code, output) = Proc.Run(Path.Combine(Dir, "bin", "mysql.exe"),
            $"-u root{pw} -h 127.0.0.1 -P {Port} -e \"CREATE DATABASE IF NOT EXISTS `{name}` " +
            "CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;\"");
        log(code == 0 ? L.T($"Base de datos '{name}' creada.") : L.T($"No se pudo crear la base de datos '{name}': {output}"));
        return code == 0;
    }

    /// <summary>Escribe my.ini y lo valida con mysqld --validate-config (no inicia MySQL).</summary>
    public (int Code, string Output) TestConfig()
    {
        WriteIni();
        return Proc.Run(Path.Combine(Dir!, "bin", "mysqld.exe"),
            $"--defaults-file=\"{Paths.MySqlIni}\" --validate-config");
    }

    private void WriteIni()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Paths.MySqlIni)!);
        Directory.CreateDirectory(Paths.Logs);
        File.WriteAllText(Paths.MySqlIni, $"""
            # Generado por Servix
            [client]
            port={Cfg.MySqlPort}

            [mysqld]
            basedir="{Paths.Fwd(Dir!)}"
            datadir="{Paths.Fwd(Cfg.MySqlDataDir)}"
            port={Cfg.MySqlPort}
            log-error="{Paths.Fwd(Paths.Logs)}/mysql_error.log"
            key_buffer_size=256M
            max_allowed_packet=512M
            table_open_cache=256
            sort_buffer_size=1M
            read_buffer_size=1M
            read_rnd_buffer_size=4M
            myisam_sort_buffer_size=64M
            thread_cache_size=8
            secure-file-priv=""
            explicit_defaults_for_timestamp=1

            [mysqldump]
            quick
            max_allowed_packet=512M

            """);
    }
}

// ───────────────────────────── Mailpit ─────────────────────────────
public class MailpitService(Config cfg) : Service(cfg)
{
    public override string Name => L.T("Mailpit");
    protected override string[] Processes => ["mailpit"];
    public override bool Enabled => Cfg.MailpitEnabled;
    public string? Dir => Versions.Resolve(Cfg.BinRoot, "mailpit", null,
        d => File.Exists(Path.Combine(d, "mailpit.exe")));
    public override string Version => Dir == null ? L.T("(no encontrado)") : Versions.Number(Path.GetFileName(Dir));
    public override int Port => Cfg.MailpitSmtpPort;
    public override string PortText => $"{Cfg.MailpitSmtpPort}/{Cfg.MailpitWebPort}";
    public string WebUrl => $"http://localhost:{Cfg.MailpitWebPort}";

    public override async Task StartAsync(Action<string> log)
    {
        if (IsRunning) return;
        if (Dir == null) { log(L.T("Mailpit: no se encontró en bin\\mailpit.")); return; }
        if (PortBusy(log)) return;
        var php = Versions.Resolve(Cfg.BinRoot, "php", Cfg.PhpVersion, Versions.IsApachePhp);
        if (PhpMail.Configure(Cfg, php) is string mailMsg) log(mailMsg);

        Proc.StartHidden(Path.Combine(Dir, "mailpit.exe"),
            $"--smtp 127.0.0.1:{Cfg.MailpitSmtpPort} --listen 127.0.0.1:{Cfg.MailpitWebPort}");
        if (await Net.WaitAsync(Port, true, 10000))
            log(L.T($"Mailpit {Version} iniciado (SMTP {Cfg.MailpitSmtpPort}, web {WebUrl})."));
        else
            log(L.T("Mailpit no respondió."));
    }

    public override async Task StopAsync(Action<string> log)
    {
        Proc.KillUnder("mailpit", Path.Combine(Cfg.BinRoot, "mailpit"));
        await Net.WaitAsync(Port, false, 5000);
        log(L.T("Mailpit detenido."));
    }
}
