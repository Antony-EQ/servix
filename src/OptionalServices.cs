namespace Servix;

// ───────────────────────────── Nginx + PHP (FastCGI) ─────────────────────────────
public class NginxService(Config cfg) : Service(cfg)
{
    private const int PhpWorkers = 4;

    public override string Name => L.T("Nginx");
    protected override string[] Processes => ["nginx"];
    public override bool Enabled => Cfg.NginxEnabled;
    public string? Dir => Versions.Resolve(Cfg.BinRoot, "nginx", null, d => File.Exists(Path.Combine(d, "nginx.exe")));
    public string? PhpDir => Versions.Resolve(Cfg.BinRoot, "php", Cfg.PhpVersion,
        d => File.Exists(Path.Combine(d, "php-cgi.exe")));
    public override string Version => Dir == null ? L.T("(no encontrado)") : Versions.Number(Path.GetFileName(Dir));
    public override int Port => Cfg.NginxPort;
    public override string PortText => Cfg.SslEnabled ? $"{Cfg.NginxPort} · {Cfg.NginxSslPort}" : Cfg.NginxPort.ToString();

    private static string Prefix => Path.Combine(Paths.Tmp, "nginx");          // logs\ y temp\ internos de nginx
    public static string ConfFile => Path.Combine(Paths.Etc, "nginx", "nginx.conf");
    public static string CustomDir => Path.Combine(Paths.Etc, "nginx", "custom"); // tus .conf propios

    public override async Task StartAsync(Action<string> log)
    {
        if (IsRunning) return;
        if (Dir == null) { log(L.T("Nginx: no se encontró en bin\\nginx.")); return; }
        if (PhpDir == null) { log(L.T("Nginx: no se encontró php-cgi.exe en bin\\php.")); return; }
        if (PortBusy(log)) return;
        for (int i = 0; i < PhpWorkers; i++)
            if (Net.IsListening(Cfg.PhpCgiPort + i))
            {
                log(L.T($"Nginx: el puerto {Cfg.PhpCgiPort + i} (PHP FastCGI) ya está en uso."));
                return;
            }

        var sites = VirtualHosts.Scan(Cfg);
        _ = HostsFile.EnsureInBackground(sites.Select(s => s.Host).ToList(), log);
        var test = TestConfig(log);
        if (test.Code != 0) { log(L.T("Nginx: error en la configuración:\r\n") + test.Output); return; }

        // PHP por FastCGI: varios procesos para atender peticiones en paralelo.
        var env = new Dictionary<string, string>
        {
            ["PHP_FCGI_MAX_REQUESTS"] = "0", // sin esto php-cgi se cierra tras 500 peticiones
            ["PATH"] = PhpDir + ";" + Environment.GetEnvironmentVariable("PATH"),
        };
        var phpCgi = Path.Combine(PhpDir, "php-cgi.exe");
        var ini = Path.Combine(PhpDir, "php.ini");
        for (int i = 0; i < PhpWorkers; i++)
            Proc.StartHidden(phpCgi, $"-b 127.0.0.1:{Cfg.PhpCgiPort + i}" + (File.Exists(ini) ? $" -c \"{ini}\"" : ""), env);
        // Sitios con otra versión de PHP (los comparte con Apache si ya están encendidos).
        await PhpPools.EnsureRunning(Cfg, PhpPools.Needed(Cfg, sites, PhpDir), log);

        Proc.StartHidden(Path.Combine(Dir, "nginx.exe"), $"-p \"{Paths.Fwd(Prefix)}/\" -c \"{ConfFile}\"");
        if (await Net.WaitAsync(Port, true, 10000))
            log(L.T($"Nginx {Version} iniciado en el puerto {Port}{(Cfg.SslEnabled ? L.T($" y {Cfg.NginxSslPort} (SSL)") : "")} ") +
                L.T($"con PHP {Versions.Number(Path.GetFileName(PhpDir))} (FastCGI)."));
        else
            log(L.T($"Nginx no respondió. Revisa {Path.Combine(Paths.Logs, "nginx_error.log")}"));
    }

    public override async Task StopAsync(Action<string> log)
    {
        Proc.KillUnder("nginx", Path.Combine(Cfg.BinRoot, "nginx"));
        // Solo sus propios php-cgi: los de los sitios con otra versión los puede estar usando Apache.
        Proc.KillListening("php-cgi", Enumerable.Range(Cfg.PhpCgiPort, PhpWorkers).ToList());
        if (!Net.IsListening(Cfg.ApachePort)) PhpPools.StopAll(Cfg);
        log(await Net.WaitAsync(Port, false, 10000) ? L.T("Nginx detenido.") : L.T($"Nginx: el puerto {Port} sigue ocupado."));
    }

    public async Task RestartAsync(Action<string> log)
    {
        if (IsRunning) await StopAsync(log);
        await StartAsync(log);
    }

    /// <summary>Escribe nginx.conf y lo valida con nginx -t (no inicia Nginx).</summary>
    public (int Code, string Output) TestConfig(Action<string>? log = null)
    {
        var sites = VirtualHosts.Scan(Cfg);
        if (PhpMail.Configure(Cfg, PhpDir) is string mailMsg) log?.Invoke(mailMsg);
        if (Cfg.SslEnabled) Ssl.EnsureSiteCert(sites.Select(s => s.Host), log);
        WriteConf(sites);
        return Proc.Run(Path.Combine(Dir!, "nginx.exe"), $"-t -p \"{Paths.Fwd(Prefix)}/\" -c \"{ConfFile}\"");
    }

    private void WriteConf(List<Site> sites)
    {
        foreach (var d in new[] { Path.Combine(Prefix, "logs"), Path.Combine(Prefix, "temp"), CustomDir, Paths.Logs })
            Directory.CreateDirectory(d);

        var nginx = Paths.Fwd(Dir!);
        var prefix = Paths.Fwd(Prefix);
        var logs = Paths.Fwd(Paths.Logs);
        var www = Paths.Fwd(Cfg.WwwRoot);
        var upstream = string.Join("\n", Enumerable.Range(0, PhpWorkers)
            .Select(i => $"        server 127.0.0.1:{Cfg.PhpCgiPort + i};"));

        string Listen(bool isDefault) =>
            $"listen {Cfg.NginxPort}{(isDefault ? " default_server" : "")};" +
            (Cfg.SslEnabled
                ? $"\n        listen {Cfg.NginxSslPort} ssl{(isDefault ? " default_server" : "")};" +
                  $"\n        ssl_certificate \"{Paths.Fwd(Ssl.SiteCert)}\";" +
                  $"\n        ssl_certificate_key \"{Paths.Fwd(Ssl.SiteKey)}\";"
                : "");

        var php = $$"""
                location ~ \.php$ {
                    try_files $uri =404;
                    fastcgi_pass php_upstream;
                    fastcgi_index index.php;
                    fastcgi_param SCRIPT_FILENAME $document_root$fastcgi_script_name;
                    include "{{nginx}}/conf/fastcgi_params";
                    fastcgi_read_timeout 300;
                }
        """;

        // Cada sitio sale de la plantilla editable (etc\templates\nginx-site.conf),
        // salvo los que tienen su propio archivo en etc\nginx\custom.
        var servers = string.Join("\n", sites.Where(s => !SiteTemplates.IsCustom(false, s.Host))
            .Select(s => PhpPools.For(Cfg, s, PhpDir) is string own
                ? SiteTemplates.Nginx(Cfg, s, Dir!).Replace("fastcgi_pass php_upstream;", $"fastcgi_pass {PhpPools.NginxUpstream(own)};")
                : SiteTemplates.Nginx(Cfg, s, Dir!)));
        var pools = PhpPools.NginxConf(Cfg, PhpPools.Needed(Cfg, sites, PhpDir));

        File.WriteAllText(ConfFile, $$"""
            # Generado por Servix: no lo edites, se reescribe al iniciar.
            # Pon tus configuraciones propias en etc/nginx/custom/*.conf
            worker_processes  1;
            error_log  "{{logs}}/nginx_error.log" warn;
            pid        "{{prefix}}/nginx.pid";

            events {
                worker_connections  1024;
            }

            http {
                include       "{{nginx}}/conf/mime.types";
                default_type  application/octet-stream;
                sendfile      off;
                keepalive_timeout  65;
                client_max_body_size 512M;
                access_log  "{{logs}}/nginx_access.log";

                client_body_temp_path "{{prefix}}/temp/client_body";
                fastcgi_temp_path     "{{prefix}}/temp/fastcgi";
                proxy_temp_path       "{{prefix}}/temp/proxy";
                scgi_temp_path        "{{prefix}}/temp/scgi";
                uwsgi_temp_path       "{{prefix}}/temp/uwsgi";

                upstream php_upstream {
            {{upstream}}
                }
            {{pools}}
            {{(sites.Any(s => s.ProxyPort > 0) ? ProxySites.NginxMap : "")}}

                server {
                    {{Listen(true)}}
                    server_name localhost;
                    root "{{www}}";
                    index index.php index.html index.htm;
                    autoindex on;
            {{php}}
                }

            {{servers}}

                include "{{Paths.Fwd(CustomDir)}}/*.conf";
            }

            """);
    }
}

// ───────────────────────────── Redis ─────────────────────────────
public class RedisService(Config cfg) : Service(cfg)
{
    public override string Name => L.T("Redis");
    protected override string[] Processes => ["redis-server"];
    public override bool Enabled => Cfg.RedisEnabled;
    public string? Dir => Versions.Resolve(Cfg.BinRoot, "redis", null, d => File.Exists(Path.Combine(d, "redis-server.exe")));
    public override string Version => Dir == null ? L.T("(no encontrado)") : Versions.Number(Path.GetFileName(Dir));
    public override int Port => Cfg.RedisPort;
    private static string DataDir => Path.Combine(Paths.Root, "data", "redis");

    public override async Task StartAsync(Action<string> log)
    {
        if (IsRunning) return;
        if (Dir == null) { log(L.T("Redis: no se encontró en bin\\redis.")); return; }
        if (PortBusy(log)) return;
        Directory.CreateDirectory(DataDir);
        Proc.StartHidden(Path.Combine(Dir, "redis-server.exe"),
            $"--port {Port} --bind 127.0.0.1 --dir \"{DataDir}\" --logfile \"{Path.Combine(Paths.Logs, "redis.log")}\"");
        log(await Net.WaitAsync(Port, true, 10000)
            ? L.T($"Redis {Version} iniciado en el puerto {Port}.")
            : L.T($"Redis no respondió. Revisa {Path.Combine(Paths.Logs, "redis.log")}"));
    }

    public override async Task StopAsync(Action<string> log)
    {
        // Apagado limpio: guarda los datos en data\redis\dump.rdb
        if (Dir != null && IsRunning)
            Proc.Run(Path.Combine(Dir, "redis-cli.exe"), $"-p {Port} shutdown", 10000);
        if (!await Net.WaitAsync(Port, false, 10000))
        {
            Proc.KillUnder("redis-server", Path.Combine(Cfg.BinRoot, "redis"));
            await Net.WaitAsync(Port, false, 5000);
        }
        log(IsRunning ? L.T($"Redis: el puerto {Port} sigue ocupado.") : L.T("Redis detenido."));
    }
}

// ───────────────────────────── Memcached ─────────────────────────────
public class MemcachedService(Config cfg) : Service(cfg)
{
    public override string Name => L.T("Memcached");
    protected override string[] Processes => ["memcached"];
    public override bool Enabled => Cfg.MemcachedEnabled;
    public string? Dir => Versions.Resolve(Cfg.BinRoot, "memcached", null, d => File.Exists(Path.Combine(d, "memcached.exe")));
    public override string Version => Dir == null ? L.T("(no encontrado)") : Versions.Number(Path.GetFileName(Dir));
    public override int Port => Cfg.MemcachedPort;

    public override async Task StartAsync(Action<string> log)
    {
        if (IsRunning) return;
        if (Dir == null) { log(L.T("Memcached: no se encontró en bin\\memcached.")); return; }
        if (PortBusy(log)) return;
        Proc.StartHidden(Path.Combine(Dir, "memcached.exe"), $"-p {Port} -U 0 -l 127.0.0.1 -m 64");
        log(await Net.WaitAsync(Port, true, 10000)
            ? L.T($"Memcached {Version} iniciado en el puerto {Port}.")
            : L.T("Memcached no respondió."));
    }

    public override async Task StopAsync(Action<string> log)
    {
        Proc.KillUnder("memcached", Path.Combine(Cfg.BinRoot, "memcached"));
        log(await Net.WaitAsync(Port, false, 5000) ? L.T("Memcached detenido.") : L.T($"Memcached: el puerto {Port} sigue ocupado."));
    }
}
