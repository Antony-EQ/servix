using System.Diagnostics;
using Microsoft.Win32;

namespace Servix;

/// <summary>
/// Instalación y desinstalación de Servix. El instalador es el mismo Servix.exe (con .NET incluido) renombrado como
/// Servix-Setup-x.y.z.exe: se copia a &lt;carpeta&gt;\app\Servix.exe y crea accesos directos y la entrada de desinstalación.
/// </summary>
public static class Installer
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Servix";

    public static bool IsSetupExe =>
        Path.GetFileName(Environment.ProcessPath ?? "").StartsWith("Servix-Setup", StringComparison.OrdinalIgnoreCase);

    public static string DefaultFolder => @"C:\Servix";

    /// <summary>Carpeta de una instalación anterior (para proponerla al actualizar).</summary>
    public static string? InstalledFolder()
    {
        using var k = Registry.CurrentUser.OpenSubKey(UninstallKey);
        return k?.GetValue("InstallLocation") as string;
    }

    public sealed record Options(string Folder, bool DesktopShortcut, bool StartMenu, bool StartWithWindows, bool VcRedist, bool Essentials,
        bool Register = true);

    /// <summary>¿Hace falta instalar los runtimes de Visual C++ (los usan Apache y PHP)?</summary>
    public static bool NeedsVcRedist()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\X64");
        if (k?.GetValue("Installed") is not int installed || installed != 1) return true;
        return k.GetValue("Minor") is not int minor || minor < 50; // las compilaciones VS18 de Apache/PHP piden 14.50+
    }

    public static async Task InstallAsync(Options o, Action<string> log)
    {
        var app = Path.Combine(o.Folder, "app");
        var exe = Path.Combine(app, "Servix.exe");

        // Si Servix ya está instalado y abierto, se cierra para poder reemplazarlo (los servicios siguen).
        foreach (var p in Process.GetProcessesByName("Servix"))
        {
            try
            {
                if (string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                {
                    log(L.T("Cerrando el Servix que está abierto..."));
                    p.Kill();
                    p.WaitForExit(5000);
                }
            }
            catch { /* sin acceso */ }
        }

        log(L.T($"Copiando Servix a {app}..."));
        Directory.CreateDirectory(app);
        foreach (var d in new[] { "bin", "www", "data", "etc", "logs", "tmp" }) Directory.CreateDirectory(Path.Combine(o.Folder, d));
        await Task.Run(() => File.Copy(Environment.ProcessPath!, exe, overwrite: true));
        // Instalación silenciosa con --essentials (winget): lo básico se descarga al abrir Servix por primera vez,
        // igual que con el instalador visual. Solo si bin está vacío (en una actualización ya está todo).
        if (o.Essentials && !Directory.EnumerateFileSystemEntries(Path.Combine(o.Folder, "bin")).Any())
            File.WriteAllText(Path.Combine(app, ".first-run"), "");
        // Restos de una versión anterior que no usaba .NET incluido.
        foreach (var old in new[] { "Servix.dll", "Servix.deps.json", "Servix.runtimeconfig.json", "Servix.pdb", "QRCoder.dll" })
            try { File.Delete(Path.Combine(app, old)); } catch { /* en uso */ }

        if (o.StartMenu) Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Servix.lnk"), exe);
        if (o.DesktopShortcut) Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Servix.lnk"), exe);
        if (o.StartWithWindows)
        {
            using (var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                run.SetValue("Servix", $"\"{exe}\" --minimized");
            // Servix aplica su configuración al abrirse: se guarda ahí también para que no lo quite.
            var json = Path.Combine(o.Folder, "servix.json");
            var node = File.Exists(json) ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(json)) as System.Text.Json.Nodes.JsonObject : null;
            node ??= new System.Text.Json.Nodes.JsonObject();
            node["StartWithWindows"] = true;
            File.WriteAllText(json, node.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }

        if (o.Register)
        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", "Servix");
            k.SetValue("DisplayVersion", L.Version);
            k.SetValue("Publisher", "Servix");
            k.SetValue("DisplayIcon", exe);
            k.SetValue("InstallLocation", o.Folder);
            k.SetValue("UninstallString", $"\"{exe}\" --uninstall");
            // Sin preguntas y conservando proyectos y bases de datos (lo usa winget uninstall).
            k.SetValue("QuietUninstallString", $"\"{exe}\" --uninstall --quiet");
            k.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord);
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }

        if (o.VcRedist && NeedsVcRedist())
        {
            log(L.T("Descargando los runtimes de Visual C++ (los usan Apache y PHP)..."));
            var file = Path.Combine(Path.GetTempPath(), "servix-vc_redist.x64.exe");
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
                await File.WriteAllBytesAsync(file, await http.GetByteArrayAsync("https://aka.ms/vc14/vc_redist.x64.exe"));
            log(L.T("Instalando los runtimes de Visual C++ (Windows pedirá permiso)..."));
            try
            {
                using var p = Process.Start(new ProcessStartInfo(file, "/install /quiet /norestart") { UseShellExecute = true, Verb = "runas" })!;
                await p.WaitForExitAsync();
                // 0 = listo, 1638 = ya había una versión igual o más nueva, 3010 = listo (pide reiniciar)
                log(p.ExitCode is 0 or 1638 or 3010 ? L.T("Runtimes de Visual C++ listos.")
                    : L.T($"Los runtimes de Visual C++ terminaron con el código {p.ExitCode}."));
            }
            catch (System.ComponentModel.Win32Exception)
            {
                log(L.T("Se canceló la instalación de los runtimes de Visual C++ (puedes instalarlos después desde Microsoft)."));
            }
            try { File.Delete(file); } catch { /* temporal */ }
        }
        log(L.T("Servix quedó instalado."));
    }

    private static string? ShortcutTarget(string lnk)
    {
        if (!File.Exists(lnk)) return null;
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            return (string)shell.CreateShortcut(lnk).TargetPath;
        }
        catch { return null; }
    }

    private static void Shortcut(string lnk, string target)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell")!;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic sc = shell.CreateShortcut(lnk);
            sc.TargetPath = target;
            sc.WorkingDirectory = Path.GetDirectoryName(target);
            sc.IconLocation = target + ",0";
            sc.Description = "Servix";
            sc.Save();
        }
        catch { /* sin accesos directos */ }
    }

    // ───────────────────────────── Desinstalar ─────────────────────────────
    /// <summary>
    /// Quita Servix: apaga los servicios, borra accesos directos, inicio automático, entradas del PATH, el bloque del
    /// archivo hosts y la entrada de desinstalación. www, data y backups se conservan salvo que se pida borrarlos.
    /// </summary>
    public static void Uninstall(bool deleteData, bool clearHosts = true)
    {
        var root = Paths.Root;
        var cfg = Config.Load();
        List<Service> services =
        [
            new ApacheService(cfg), new MySqlService(cfg), new MailpitService(cfg), new NginxService(cfg),
            new RedisService(cfg), new MemcachedService(cfg), new MariaDbService(cfg), new PostgresService(cfg), new MongoService(cfg),
        ];
        // Solo se apagan los servicios que corren desde ESTA instalación: Servix reconoce los servicios por su puerto,
        // y otra instalación (u otro programa) podría estar usando los mismos puertos.
        var ownBin = Path.Combine(root, "bin");
        bool RunsHere(string process) => Process.GetProcessesByName(process).Any(p =>
        {
            try { return (p.MainModule?.FileName ?? "").StartsWith(ownBin, StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        });
        var processOf = new Dictionary<Type, string[]>
        {
            [typeof(ApacheService)] = ["httpd"], [typeof(MySqlService)] = ["mysqld"], [typeof(MailpitService)] = ["mailpit"],
            [typeof(NginxService)] = ["nginx"], [typeof(RedisService)] = ["redis-server"], [typeof(MemcachedService)] = ["memcached"],
            [typeof(MariaDbService)] = ["mariadbd", "mysqld"], [typeof(PostgresService)] = ["postgres"], [typeof(MongoService)] = ["mongod"],
        };
        var mine = services.Where(s => processOf[s.GetType()].Any(RunsHere)).ToList();
        try { ServiceGroup.StopAsync(mine, _ => { }).Wait(TimeSpan.FromSeconds(60)); } catch { /* sigue */ }
        foreach (var name in new[] { "httpd", "mysqld", "mariadbd", "postgres", "mongod", "nginx", "php-cgi", "redis-server", "memcached", "mailpit" })
            try { Proc.KillUnder(name, Path.Combine(root, "bin")); } catch { /* ya cerrado */ }

        var exe = Path.Combine(root, "app", "Servix.exe");
        foreach (var lnk in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Servix.lnk"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Servix.lnk"),
                 })
            if (ShortcutTarget(lnk) is string t && t.Equals(exe, StringComparison.OrdinalIgnoreCase))
                try { File.Delete(lnk); } catch { /* en uso */ }
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (run?.GetValue("Servix") is string cmd && cmd.Contains(exe, StringComparison.OrdinalIgnoreCase)) run.DeleteValue("Servix");
        }
        catch { /* sin acceso */ }
        try { if (cfg.WindowsPath.Length > 0) WinPath.Apply([], cfg.WindowsPath.Split(';')); } catch { /* sin acceso */ }
        if (clearHosts) try { HostsFile.Ensure([], _ => { }); } catch { /* sin permiso: queda el bloque */ } // vacía el bloque de Servix
        try
        {
            // La entrada de "Aplicaciones instaladas" solo se quita si es de esta instalación.
            if (string.Equals(InstalledFolder()?.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        }
        catch { /* no existe */ }

        // Se borra lo que es de Servix; los datos del usuario solo si lo pidió.
        var keep = deleteData ? [] : new[] { "www", "data", "backups" };
        foreach (var dir in Directory.GetDirectories(root))
        {
            var name = Path.GetFileName(dir);
            if (keep.Contains(name, StringComparer.OrdinalIgnoreCase) || name.Equals("app", StringComparison.OrdinalIgnoreCase)) continue;
            try { Directory.Delete(dir, true); } catch { /* en uso */ }
        }
        foreach (var f in Directory.GetFiles(root)) try { File.Delete(f); } catch { /* en uso */ }

        // El ejecutable en uso no puede borrarse a sí mismo: lo borra un cmd cuando Servix termina.
        var cleanup = $"/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{Path.Combine(root, "app")}\"" +
                      (deleteData ? $" & rmdir /s /q \"{root}\"" : "");
        Process.Start(new ProcessStartInfo("cmd.exe", cleanup) { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
    }
}
