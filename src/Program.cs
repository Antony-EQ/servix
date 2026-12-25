namespace Servix;

internal static class Program
{
    /// <summary>Recién instalado con "Descargar lo básico": Quick add instala Apache, PHP, MySQL, Mailpit y Composer.</summary>
    public static bool FirstRun { get; private set; }

    [STAThread]
    private static int Main(string[] args)
    {
        // Tema claro u oscuro, antes de crear cualquier ventana. (El instalador no lee la configuración.)
        var theme = "auto";
        if (!Installer.IsSetupExe && File.Exists(Paths.ConfigFile))
            try { theme = Config.Load().Theme; } catch { /* config dañada: se usa el de Windows */ }
        Theme.Init(theme);

        // Instalador: el mismo Servix.exe renombrado como Servix-Setup-x.y.z.exe.
        // (Antes de Config.Load, para no crear archivos de configuración en la carpeta de descargas.)
        // Instalación silenciosa: Servix-Setup.exe --install ["C:\Servix"] [--location <carpeta>] [--desktop] [--startmenu]
        //                        [--autostart] [--vcredist] [--essentials]
        // Sin carpeta se usa la de la instalación anterior (o C:\Servix); --location tiene prioridad (la usa winget).
        if (Installer.IsSetupExe && args.Length >= 1 && args[0] == "--install")
        {
            L.Apply("auto");
            var loc = Array.IndexOf(args, "--location");
            var folder = loc >= 0 && loc + 1 < args.Length ? args[loc + 1]
                : args.Length >= 2 && !args[1].StartsWith("--") ? args[1]
                : Installer.InstalledFolder() ?? Installer.DefaultFolder;
            var o = new Installer.Options(folder, args.Contains("--desktop"), args.Contains("--startmenu"),
                args.Contains("--autostart"), args.Contains("--vcredist"), args.Contains("--essentials"));
            try { Installer.InstallAsync(o, _ => { }).GetAwaiter().GetResult(); return 0; }
            catch { return 1; }
        }

        // Actualización lanzada desde Servix: Servix-Setup.exe --update <carpeta> --pid N
        if (Installer.IsSetupExe && args.Length >= 2 && args[0] == "--update")
        {
            L.Apply("auto");
            var i = Array.IndexOf(args, "--pid");
            var pid = i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var n) ? n : 0;
            return Updater.RunUpdate(args[1], pid);
        }

        if (Installer.IsSetupExe && args.Length == 0)
        {
            L.Apply("auto");
            ApplicationConfiguration.Initialize();
            Application.Run(new SetupForm());
            return 0;
        }

        // Modo auxiliar: se relanza con permisos de administrador solo para escribir el archivo hosts.
        if (args.Length == 2 && args[0] == "--hosts")
        {
            try
            {
                HostsFile.WriteBlock(File.ReadAllLines(args[1]));
                return 0;
            }
            catch
            {
                return 1;
            }
        }

        // Modo diagnóstico: genera la configuración y la valida sin iniciar servicios.
        if (args.Length == 1 && args[0] == "--check")
            return Check.Run();

        // Importación sin interfaz: Servix.exe --import-laragon [carpeta]  (registro en logs\import.txt)
        if (args.Length >= 1 && args[0] == "--import-laragon")
        {
            var src = args.Length > 1 ? args[1] : LaragonImporter.DefaultSource;
            var cfg = Config.Load();
            Directory.CreateDirectory(Paths.Logs);
            var logFile = Path.Combine(Paths.Logs, "import.txt");
            File.WriteAllText(logFile, "");
            return LaragonImporter.Run(src, cfg, m => File.AppendAllText(logFile, m + Environment.NewLine)) ? 0 : 1;
        }

        // Herramienta de compilación: genera el .ico del ejecutable a partir del logotipo.
        if (args.Length == 2 && args[0] == "--make-icon")
        {
            using var f = File.Create(args[1]);
            Theme.WriteIco(f);
            return 0;
        }

        L.Apply(Config.Load().Language);

        if (args.Length >= 1 && args[0] == "--uninstall")
        {
            // Silenciosa: --uninstall --quiet [--delete-data] [--keep-hosts]
            if (args.Contains("--quiet"))
            {
                Installer.Uninstall(args.Contains("--delete-data"), clearHosts: !args.Contains("--keep-hosts"));
                return 0;
            }
            ApplicationConfiguration.Initialize();
            return RunUninstall();
        }

        // Comandos de terminal: servix reload | start | stop | restart | status | help
        if (Cli.IsCommand(args)) return Cli.Run(args);

        // Modo de prueba: ventana de compartir en estado "Conectando..." (sin abrir ningún túnel).
        if (args.Length == 1 && args[0] == "--share-dialog")
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new ShareForm("sitio.test"));
            return 0;
        }

        // Modo de prueba: administrador de certificados.
        if (args.Length == 1 && args[0] == "--certs")
        {
            ApplicationConfiguration.Initialize();
            var cfg = Config.Load();
            Application.Run(new CertManagerForm(_ => { }, () => Task.CompletedTask, () => VirtualHosts.Scan(cfg).Select(s => s.Host)));
            return 0;
        }

        // Modo de prueba: busca, descarga e instala la actualización sin preguntar (lo mismo que el botón "Actualizar").
        if (args.Length == 1 && args[0] == "--update-test")
        {
            L.Apply("auto");
            var log = Path.Combine(Paths.Logs, "update-test.txt");
            Directory.CreateDirectory(Paths.Logs);
            void W(string m) => File.AppendAllText(log, m + Environment.NewLine);
            try
            {
                var r = Updater.CheckAsync().GetAwaiter().GetResult();
                W($"actual {L.Version}; publicada {(r == null ? "ninguna más nueva" : r.Version + " " + r.Url + " sha256=" + r.Sha256)}");
                if (r == null) return 0;
                var file = Updater.DownloadAsync(r, p => { if (p % 25 == 0) W($"{p}%"); }).GetAwaiter().GetResult();
                W("descargado y verificado: " + file);
                Updater.Launch(file);
                W("instalador lanzado");
                return 0;
            }
            catch (Exception ex) { W("error: " + ex.Message); return 1; }
        }

        // Modo de prueba: abre solo el visor de registros.
        if (args.Length is 1 or 2 && args[0] == "--logs")
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new LogViewerForm(args.Length == 2 ? Path.GetFullPath(args[1]) : null));
            return 0;
        }

        // Modo de prueba: abre solo la ventana de Quick add.
        if (args.Length == 1 && args[0] == "--quickadd")
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new QuickAddForm(Config.Load(), _ => { }));
            return 0;
        }

        // Modo de prueba: abre solo la ventana de preferencias (no guarda nada).
        if (args.Length == 1 && args[0] == "--prefs")
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new PreferencesForm(Config.Load()));
            return 0;
        }

        using var mutex = new Mutex(true, "Servix-SingleInstance", out bool isNew);
        if (!isNew && args.Contains("--restart"))
        {
            // Reinicio tras cambiar el idioma: espera a que la instancia anterior termine de cerrarse.
            try { isNew = mutex.WaitOne(TimeSpan.FromSeconds(15)); }
            catch (AbandonedMutexException) { isNew = true; }
        }
        if (!isNew)
        {
            MessageBox.Show(L.T("Servix ya está abierto (revisa el icono junto al reloj)."), L.T("Servix"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        ApplicationConfiguration.Initialize();
        FirstRun = args.Contains("--first-run") || ConsumeFirstRunMarker();
        Application.Run(new MainForm(startHidden: args.Contains("--minimized")));
        return 0;
    }

    private static int RunUninstall()
    {
        if (MessageBox.Show(L.T("¿Desinstalar Servix? Se apagarán sus servicios y se quitarán los accesos directos, el inicio automático y sus entradas del PATH."),
                L.T("Desinstalar Servix"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return 1;
        bool deleteData = MessageBox.Show(
            L.T($"¿Borrar también tus proyectos (www), bases de datos (data) y copias (backups)?\n\nSi eliges No, se conservan en {Paths.Root}."),
            L.T("Desinstalar Servix"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

        // Cierra la ventana de Servix si está abierta (este mismo ejecutable con otra instancia).
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("Servix"))
            if (p.Id != Environment.ProcessId)
                try { p.Kill(); p.WaitForExit(5000); } catch { /* sin acceso */ }

        Installer.Uninstall(deleteData);
        MessageBox.Show(deleteData ? L.T("Servix se desinstaló.")
                : L.T($"Servix se desinstaló. Tus proyectos y bases de datos siguen en {Paths.Root}."),
            L.T("Desinstalar Servix"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        return 0;
    }

    /// <summary>La instalación silenciosa con --essentials deja esta marca: al abrir Servix por primera vez se descarga lo básico.</summary>
    internal static string FirstRunMarker => Path.Combine(AppContext.BaseDirectory, ".first-run");

    private static bool ConsumeFirstRunMarker()
    {
        if (!File.Exists(FirstRunMarker)) return false;
        try { File.Delete(FirstRunMarker); } catch { }
        return true;
    }
}
