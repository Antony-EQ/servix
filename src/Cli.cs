using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace Servix;

/// <summary>
/// Ejecuta los comandos de servix (reload, start, stop, status) sobre una lista de servicios.
/// Lo usa tanto la ventana abierta (pedido por la terminal) como el modo directo (Servix cerrado).
/// </summary>
public sealed class CommandRunner(Config cfg, IReadOnlyList<Service> services, Action<string> log)
{
    public static readonly string[] Verbs = ["reload", "start", "stop", "restart", "status", "add", "export", "import", "help"];

    public static bool IsReadOnly(string[] args) => args.Length == 0 || args[0].ToLowerInvariant() is "status" or "help";

    private static string Key(Service s) => s.GetType().Name.Replace("Service", "").ToLowerInvariant();

    private bool Find(string name, out List<Service> found)
    {
        name = name.ToLowerInvariant();
        found = name is "all" or "todo" or "todos"
            ? services.Where(s => s.Enabled).ToList()
            : services.Where(s => Key(s) == name).ToList();
        if (found.Count > 0) return true;
        log(L.T($"Servicio desconocido: {name}. Usa: {string.Join(", ", services.Select(Key))} o all."));
        return false;
    }

    private async Task Restart(Service s)
    {
        if (s.IsRunning) await s.StopAsync(log);
        await s.StartAsync(log);
    }

    private SiteDbServices Dbs() =>
        new(services.OfType<MySqlService>().First(), services.OfType<MariaDbService>().First(), services.OfType<PostgresService>().First());

    /// <summary>PATH con las herramientas de Servix (PHP, MySQL, Composer, Node, Git) para instalar dependencias.</summary>
    private string ToolsPath()
    {
        var apache = services.OfType<ApacheService>().FirstOrDefault();
        var mysql = services.OfType<MySqlService>().FirstOrDefault();
        var dirs = new[]
        {
            apache?.PhpDir, mysql?.Dir == null ? null : Path.Combine(mysql.Dir, "bin"), Path.Combine(cfg.BinRoot, "composer"),
            Versions.Resolve(cfg.BinRoot, "nodejs", cfg.NodeVersion), Path.Combine(cfg.BinRoot, "git", "cmd"),
        };
        return string.Join(";", dirs.Where(d => d != null && Directory.Exists(d)));
    }

    public async Task<int> Execute(string[] args)
    {
        var verb = args.Length == 0 ? "help" : args[0].ToLowerInvariant();
        var target = args.Length > 1 ? args[1] : null;
        switch (verb)
        {
            case "reload":
            {
                // Sin nombre: los servidores web encendidos (aplica sitios nuevos, SSL y versión de PHP).
                List<Service> list;
                if (target == null)
                    list = services.Where(s => s is ApacheService or NginxService && s.IsRunning).ToList();
                else if (!Find(target, out list)) return 1;
                if (list.Count == 0)
                {
                    log(L.T("No hay servidores web encendidos: los sitios se aplicarán al iniciarlos."));
                    return 0;
                }
                foreach (var s in list)
                {
                    if (!s.IsRunning) { log(L.T($"{s.Name} no está en ejecución.")); continue; }
                    await Restart(s);
                }
                return list.All(s => s.IsRunning) ? 0 : 1;
            }
            case "restart":
            {
                if (!Find(target ?? "all", out var list)) return 1;
                await ServiceGroup.StopAsync(list, log);
                await ServiceGroup.StartAsync(list, log);
                return list.All(s => s.IsRunning) ? 0 : 1;
            }
            case "start":
            {
                if (!Find(target ?? "all", out var list)) return 1;
                await ServiceGroup.StartAsync(list, log);
                return list.All(s => s.IsRunning) ? 0 : 1;
            }
            case "stop":
            {
                if (!Find(target ?? "all", out var list)) return 1;
                await ServiceGroup.StopAsync(list, log);
                return list.Any(s => s.IsRunning) ? 1 : 0;
            }
            case "add":
            {
                // Instala programas con Quick add sin abrir la ventana: servix add apache php mysql
                var ids = args.Skip(1).Select(a => a.ToLowerInvariant()).ToList();
                if (ids is ["basics" or "basico" or "básico"]) ids = [.. QuickAdd.Essentials];
                if (ids.Count == 0)
                {
                    log(L.T($"Uso: servix add <paquete> [...]  (o: servix add basics). Paquetes: {string.Join(", ", QuickAdd.Catalog.Select(p => p.Id))}"));
                    return 1;
                }
                bool ok = true;
                foreach (var id in ids)
                {
                    var pkg = QuickAdd.Catalog.FirstOrDefault(p => p.Id == id);
                    if (pkg == null) { log(L.T($"Paquete desconocido: {id}.")); ok = false; continue; }
                    ok &= await QuickAdd.InstallRecommended(pkg, cfg, log);
                }
                return ok ? 0 : 1;
            }
            case "export":
            {
                // servix export <sitio> <archivo.zip>: archivos y base de datos de MySQL.
                if (args.Length < 3) { log(L.T("Uso: servix export <sitio> <archivo.zip>")); return 1; }
                var name = args[1].ToLowerInvariant();
                var site = VirtualHosts.Scan(cfg).FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                                                                     || s.Host.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (site == null) { log(L.T($"No hay ningún sitio llamado {args[1]}.")); return 1; }
                var php = PhpPools.Chosen(cfg, site) is string d ? Path.GetFileName(d) : null;
                await SiteArchive.ExportAsync(cfg, Dbs(), site, php, Path.GetFullPath(args[2]), log);
                return 0;
            }
            case "import":
            {
                // servix import <archivo.zip> [nombre] [--tasks]: crea el sitio en www con su base de datos.
                var enableTasks = args.Any(a => a.Equals("--tasks", StringComparison.OrdinalIgnoreCase));
                args = args.Where(a => !a.Equals("--tasks", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (args.Length < 2) { log(L.T("Uso: servix import <archivo.zip> [nombre] [--tasks]")); return 1; }
                var zip = Path.GetFullPath(args[1]);
                var manifest = SiteArchive.ReadManifest(zip);
                var name = args.Length > 2 ? args[2] : manifest.Name;
                if (PromptForm.ValidName(name) is string bad) { log(bad); return 1; }
                if (Directory.Exists(ProjectCreator.DirFor(cfg, name)) || cfg.ProxySites.ContainsKey(name))
                {
                    log(L.T($"Ya hay un sitio llamado {name}: indica otro nombre (servix import <archivo.zip> <nombre>)."));
                    return 1;
                }
                await SiteArchive.ImportAsync(cfg, Dbs(), zip, name, ToolsPath(), log, enableTasks);
                // Apache necesita reiniciarse para servir el sitio nuevo.
                foreach (var web in services.Where(s => s is ApacheService or NginxService && s.IsRunning)) await Restart(web);
                await HostsFile.Pending;
                return 0;
            }
            case "status":
            {
                foreach (var s in services.Where(s => s.Enabled))
                {
                    var state = s.IsRunning ? L.T("en ejecución") : L.T("detenido");
                    log($"{s.Name,-10} {state,-14} {L.T("puerto")} {s.PortText,-12} {Versions.Number(s.Version)}");
                }
                var sites = VirtualHosts.Scan(cfg);
                log(L.T($"Sitios: {string.Join(", ", sites.Select(x => x.Host))}"));
                return 0;
            }
            default:
                log(Cli.HelpText);
                return verb == "help" ? 0 : 1;
        }
    }
}

/// <summary>Lado de la terminal: "servix reload" habla con la ventana abierta o, si está cerrada, actúa directo.</summary>
public static class Cli
{
    /// <summary>
    /// Canal propio de cada instalación (usuario + carpeta): si hay dos Servix en la PC,
    /// el comando de una no habla con la ventana de la otra.
    /// </summary>
    public static string PipeName =>
        "Servix-Command-" + Environment.UserName + "-" +
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Paths.Root.TrimEnd('\\').ToLowerInvariant())))[..12];
    public const char Separator = '\u001f';
    public const char End = '\u0004';

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int handle);

    public static bool IsCommand(string[] args) =>
        args.Length > 0 && (CommandRunner.Verbs.Contains(args[0].ToLowerInvariant()) || args[0] is "-h" or "--help" or "/?");

    public static string HelpText => L.En
        ? """
          Usage: servix <command> [service]

            reload            Reloads the sites (restarts Apache/Nginx if they are running)
            reload apache     Restarts Apache          reload nginx   Restarts Nginx
            start [service]   Starts one service or all
            stop [service]    Stops one service or all
            restart [service] Restarts one service or all
            status            Shows the services and sites
            add <package...>  Installs programs with Quick add (add basics = Apache, PHP, MySQL, Mailpit, Composer)
            export <site> <file.zip>     Exports a site (files and MySQL database)
            import <file.zip> [name] [--tasks]  Imports an exported site (--tasks: enables its tasks)

          Services: apache, mysql, mailpit, nginx, redis, memcached, mariadb, postgres, mongo, all
          """
        : """
          Uso: servix <comando> [servicio]

            reload            Recarga los sitios (reinicia Apache/Nginx si están encendidos)
            reload apache     Reinicia Apache          reload nginx   Reinicia Nginx
            start [servicio]  Enciende un servicio o todos (all)
            stop [servicio]   Apaga un servicio o todos (all)
            restart [serv.]   Reinicia un servicio o todos
            status            Muestra el estado de los servicios y los sitios
            add <paquete...>  Instala programas con Quick add (add basics = Apache, PHP, MySQL, Mailpit, Composer)
            export <sitio> <archivo.zip>   Exporta un sitio (archivos y base de datos de MySQL)
            import <archivo.zip> [nombre] [--tasks]  Importa un sitio exportado (--tasks: activa sus tareas)

          Servicios: apache, mysql, mailpit, nginx, redis, memcached, mariadb, postgres, mongo, all
          """;

    /// <summary>Punto de entrada desde Program.Main. Devuelve el código de salida.</summary>
    public static int Run(string[] args)
    {
        // Si la salida ya va a un archivo o a otro programa (script, "> salida.txt"), se usa esa.
        // Si no, se engancha a la terminal que lanzó el comando para escribir ahí.
        if (GetStdHandle(-11) == IntPtr.Zero) AttachConsole(-1);
        if (args[0] is "-h" or "--help" or "/?") args = ["help"];
        try
        {
            // Si Servix no está abierto (no existe su mutex), se trabaja directo sin esperar al canal.
            if (!Mutex.TryOpenExisting("Servix-SingleInstance", out var running)) return Direct(args);
            running.Dispose();

            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
            try { pipe.Connect(3000); }
            catch (TimeoutException) { return Direct(args); }

            // Sin "using": al terminar, la ventana ya cerró el canal y vaciarlo de nuevo daría error.
            var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            var reader = new StreamReader(pipe, leaveOpen: true);
            writer.WriteLine(string.Join(Separator, args));
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Length > 0 && line[0] == End) return int.TryParse(line[1..], out var code) ? code : 1;
                Console.WriteLine(line);
            }
            return 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine(ex.Message);
            return 1;
        }
    }

    /// <summary>Servix está cerrado: se hace el trabajo aquí mismo.</summary>
    private static int Direct(string[] args)
    {
        var cfg = Config.Load();
        List<Service> services =
        [
            new ApacheService(cfg), new MySqlService(cfg), new MailpitService(cfg),
            new NginxService(cfg), new RedisService(cfg), new MemcachedService(cfg),
            new MariaDbService(cfg), new PostgresService(cfg), new MongoService(cfg),
        ];
        var runner = new CommandRunner(cfg, services, Console.WriteLine);
        var code = Task.Run(() => runner.Execute(args)).GetAwaiter().GetResult();
        HostsFile.Pending.GetAwaiter().GetResult(); // el proceso termina aquí: que no quede a medias
        return code;
    }

    /// <summary>Crea servix.cmd junto al ejecutable: así la terminal espera a que termine el comando.</summary>
    public static void EnsureShim()
    {
        try
        {
            var cmd = Path.Combine(AppContext.BaseDirectory, "servix.cmd");
            const string content = "@echo off\r\n\"%~dp0Servix.exe\" %*\r\nexit /b %errorlevel%\r\n";
            if (!File.Exists(cmd) || File.ReadAllText(cmd) != content) File.WriteAllText(cmd, content);
        }
        catch { /* carpeta de solo lectura */ }
    }
}
