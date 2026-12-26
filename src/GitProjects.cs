using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Servix;

/// <summary>
/// Crear un proyecto desde un repositorio Git: lo clona en www, instala sus dependencias (Composer, npm) y,
/// si es Laravel, prepara el .env con la base de datos de Servix y genera la clave.
/// </summary>
public static class GitProjects
{
    /// <summary>¿Parece la dirección de un repositorio? (https://..., git@host:usuario/repo, ssh://...)</summary>
    public static string? ValidateUrl(string url)
    {
        url = url.Trim();
        if (Regex.IsMatch(url, @"^(https?|ssh|git)://\S+$") || Regex.IsMatch(url, @"^[\w.-]+@[\w.-]+:\S+$")) return null;
        return L.T("Pega la dirección del repositorio (p. ej. https://github.com/usuario/proyecto.git).");
    }

    /// <summary>Nombre de carpeta sugerido a partir de la dirección: .../mi-proyecto.git → mi-proyecto.</summary>
    public static string SuggestName(string url)
    {
        var last = url.Trim().TrimEnd('/').Split('/', ':').LastOrDefault() ?? "";
        if (last.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) last = last[..^4];
        last = Regex.Replace(last.ToLowerInvariant(), @"[^a-z0-9-]+", "-").Trim('-');
        return last.Length > 0 ? last : "proyecto";
    }

    public static string? FindGit(Config c)
    {
        var bundled = Path.Combine(c.BinRoot, "git", "cmd", "git.exe");
        if (File.Exists(bundled)) return bundled;
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.Combine(d.Trim(), "git.exe")).FirstOrDefault(File.Exists);
    }

    /// <summary>Ejecuta un comando en una carpeta y va mostrando su salida en el registro (las líneas con texto).</summary>
    private static async Task<int> RunAsync(string exe, string args, string cwd, string path, Action<string> log, string prefix)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = cwd,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        psi.Environment["PATH"] = path;
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";        // sin preguntas en una consola que no se ve
        psi.Environment["COMPOSER_NO_INTERACTION"] = "1";
        using var p = new Process { StartInfo = psi };
        var last = DateTime.MinValue;
        void Line(string? l)
        {
            if (string.IsNullOrWhiteSpace(l)) return;
            l = Regex.Replace(l, @"\x1B\[[0-9;]*[A-Za-z]", "").Trim(); // sin colores de consola
            // Las barras de progreso escriben muchas líneas: como mucho una cada 2 segundos.
            bool progress = Regex.IsMatch(l, @"\d+%|Receiving objects|Resolving deltas|Downloading|Installing");
            if (progress && DateTime.Now - last < TimeSpan.FromSeconds(2)) return;
            last = DateTime.Now;
            log($"{prefix}: {(l.Length > 160 ? l[..160] + "…" : l)}");
        }
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        await p.WaitForExitAsync();
        return p.ExitCode;
    }

    /// <param name="devPath">PATH con php, composer, node... de Servix.</param>
    /// <param name="ensureDatabase">Crea la base de datos (enciende MySQL si hace falta).</param>
    /// <returns>true si el proyecto quedó clonado (aunque falle alguna dependencia).</returns>
    public static async Task<bool> CreateAsync(Config c, string url, string name, string devPath,
        Func<Task<bool>> ensureDatabase, Action<string> log)
    {
        var git = FindGit(c) ?? throw new InvalidOperationException(L.T("No se encontró Git (instálalo desde git-scm.com o con Quick add)."));
        var dir = ProjectCreator.DirFor(c, name);
        var path = devPath + ";" + Environment.GetEnvironmentVariable("PATH");

        log(L.T($"Git: clonando {url} en www\\{name}..."));
        if (await RunAsync(git, $"clone --progress \"{url.Trim()}\" \"{name}\"", c.WwwRoot, path, log, "git") != 0 || !Directory.Exists(dir))
        {
            log(L.T("Git: no se pudo clonar. Revisa la dirección; si el repositorio es privado, inicia sesión con Git (git clone en la terminal) y vuelve a intentarlo."));
            return false;
        }
        log(L.T("Git: repositorio clonado."));

        await InstallDependencies(c, dir, path, log);

        // Laravel: .env con la base de datos de Servix y su clave.
        if (File.Exists(Path.Combine(dir, "artisan")) && File.Exists(Path.Combine(dir, ".env.example")) && !File.Exists(Path.Combine(dir, ".env")))
        {
            var url2 = $"{(c.SslEnabled ? "https" : "http")}://{c.SiteHost(name)}";
            File.WriteAllText(Path.Combine(dir, ".env"), LaravelEnv(File.ReadAllText(Path.Combine(dir, ".env.example")), c, name, url2));
            log(L.T($"Laravel: .env creado (base de datos {name} en MySQL)."));
            var database = await ensureDatabase();
            if (File.Exists(Path.Combine(dir, "vendor", "autoload.php")))
            {
                await RunAsync("cmd.exe", "/d /c php artisan key:generate --no-ansi", dir, path, log, "artisan");
                // Sin las tablas (sesiones, caché...) Laravel da error 500 al abrirlo: se crean en la base de datos nueva.
                if (database && await RunAsync("cmd.exe", "/d /c php artisan migrate --force --no-ansi", dir, path, log, "artisan") == 0)
                    log(L.T("Laravel: tablas creadas (php artisan migrate)."));
                else if (database)
                    log(L.T("Laravel: ejecuta \"php artisan migrate\" en la terminal del proyecto para crear las tablas."));
            }
        }
        return true;
    }

    /// <summary>Instala las dependencias del proyecto si tiene composer.json (Composer) o package.json (npm).</summary>
    /// <param name="path">PATH completo con las herramientas de Servix.</param>
    public static async Task InstallDependencies(Config c, string dir, string path, Action<string> log)
    {
        // Dependencias de PHP.
        if (File.Exists(Path.Combine(dir, "composer.json")))
        {
            var phar = Path.Combine(c.BinRoot, "composer", "composer.phar");
            if (!File.Exists(phar)) log(L.T("Composer no está instalado (Quick add): no se instalaron las dependencias de PHP."));
            else
            {
                log(L.T("Composer: instalando dependencias (puede tardar unos minutos)..."));
                var code = await RunAsync("cmd.exe", $"/d /c php \"{phar}\" install --no-interaction --no-progress", dir, path, log, "composer");
                log(code == 0 ? L.T("Composer: dependencias instaladas.") : L.T("Composer terminó con errores (revisa el registro)."));
            }
        }

        // Dependencias de JavaScript.
        if (File.Exists(Path.Combine(dir, "package.json")))
        {
            log(L.T("npm: instalando dependencias (puede tardar unos minutos)..."));
            var code = await RunAsync("cmd.exe", "/d /c npm install --no-fund --no-audit", dir, path, log, "npm");
            log(code == 0 ? L.T("npm: dependencias instaladas.") : L.T("npm terminó con errores (¿está instalado Node.js? Quick add → Node.js)."));
        }
    }

    /// <summary>Ajusta el .env de Laravel: MySQL de Servix, base de datos con el nombre del proyecto y APP_URL.</summary>
    /// <param name="connection">DB_CONNECTION (mysql, mariadb, pgsql). Sin indicar: el MySQL de Servix.</param>
    public static string LaravelEnv(string example, Config c, string db, string appUrl,
        string connection = "mysql", int? port = null, string user = "root", string? password = null)
    {
        var values = new Dictionary<string, string>
        {
            ["APP_URL"] = appUrl,
            ["DB_CONNECTION"] = connection,
            ["DB_HOST"] = "127.0.0.1",
            ["DB_PORT"] = (port ?? c.MySqlPort).ToString(),
            ["DB_DATABASE"] = db,
            ["DB_USERNAME"] = user,
            ["DB_PASSWORD"] = password ?? c.MySqlRootPassword,
            ["MAIL_MAILER"] = "smtp",
            ["MAIL_HOST"] = "127.0.0.1",
            ["MAIL_PORT"] = c.MailpitSmtpPort.ToString(),
        };
        var lines = example.Replace("\r\n", "\n").Split('\n').ToList();
        foreach (var (key, value) in values)
        {
            // Laravel 11+ trae algunas comentadas ("# DB_HOST=127.0.0.1"): se activan.
            var i = lines.FindIndex(l => Regex.IsMatch(l, $@"^\s*#?\s*{key}\s*="));
            var line = $"{key}={value}";
            if (i >= 0) lines[i] = line;
            else if (key.StartsWith("DB_") || key == "APP_URL") lines.Add(line);
        }
        return string.Join(Environment.NewLine, lines);
    }
}
