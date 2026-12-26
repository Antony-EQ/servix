using System.Diagnostics;

namespace Servix;

/// <summary>Menú principal de Servix (icono junto al reloj y botón "Menú" de la ventana).</summary>
public partial class MainForm
{
    // ───────────────────────────── Ayudantes ─────────────────────────────
    private static ContextMenuStrip NewMenu()
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
        ModernMenuRenderer.Apply(menu);
        return menu;
    }

    private static ToolStripMenuItem Act(string text, Action onClick, bool enabled = true, bool check = false)
    {
        var item = new ToolStripMenuItem(text) { Enabled = enabled, Checked = check, Padding = new Padding(0, 2, 0, 2) };
        item.Click += (_, _) => onClick();
        return item;
    }

    private static ToolStripMenuItem Sub(string text, Action<ToolStripItemCollection> fill, bool enabled = true)
    {
        var item = new ToolStripMenuItem(text) { Enabled = enabled, Padding = new Padding(0, 2, 0, 2) };
        if (item.DropDown is ToolStripDropDownMenu dd)
        {
            dd.ShowImageMargin = false;
            dd.ShowCheckMargin = true;
        }
        ModernMenuRenderer.Apply(item.DropDown);
        fill(item.DropDownItems);
        if (item.DropDownItems.Count == 0) item.DropDownItems.Add(new ToolStripMenuItem(L.T("(vacío)")) { Enabled = false });
        return item;
    }

    private static ToolStripSeparator Sep() => new();

    private void OpenFile(string path, string what)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) { Log(L.T($"{what} todavía no existe ({path}).")); return; }
        // Los .conf, .ini y similares no tienen programa asociado: se abren con Notepad++ (si está) o el Bloc de notas.
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (File.Exists(path) && ext is ".conf" or ".ini" or ".log" or ".txt" or ".tpl" or ".htaccess" or "")
        {
            var npp = Path.Combine(_cfg.BinRoot, "notepad++", "notepad++.exe");
            Process.Start(new ProcessStartInfo(File.Exists(npp) ? npp : "notepad.exe", $"\"{path}\"") { UseShellExecute = false });
            return;
        }
        Proc.Open(path);
    }

    private void Run(Func<Task> op, Service? only = null) => _ = RunBusy(op, only);

    /// <summary>Carpetas que se agregan al PATH de la terminal y de los comandos (php, mysql, composer, node...).</summary>
    /// <param name="phpDir">PHP propio de un sitio (va primero en el PATH); null = el de Servix.</param>
    private string DevPath(string? phpDir = null)
    {
        var extra = new List<string?>
        {
            AppContext.BaseDirectory.TrimEnd('\\'), // servix.cmd: "servix reload" en la terminal
            phpDir ?? _apache.PhpDir,
            _mysql.Dir == null ? null : Path.Combine(_mysql.Dir, "bin"),
            Path.Combine(_cfg.BinRoot, "composer"),
            _redis.Dir,
            Versions.Resolve(_cfg.BinRoot, "nodejs", _cfg.NodeVersion),
            Path.Combine(_cfg.BinRoot, "git", "cmd"),
            Path.Combine(_cfg.BinRoot, "git", "usr", "bin"),
            Versions.Resolve(_cfg.BinRoot, "python", _cfg.PythonVersion),
            Versions.Resolve(_cfg.BinRoot, "ruby", _cfg.RubyVersion) is string ruby ? Path.Combine(ruby, "bin") : null,
            Versions.Resolve(_cfg.BinRoot, "go", _cfg.GoVersion) is string go ? Path.Combine(go, "bin") : null,
        };
        return string.Join(";", extra.Where(p => p != null && Directory.Exists(p)));
    }

    private void RefreshCardInfo()
    {
        foreach (var (s, card) in _cards)
        {
            card.Version = Versions.Number(s.Version);
            card.PortText = s.PortText;
        }
        UpdatePhpPicker();
        RefreshStatus();
        SyncWindowsPath();
    }

    private IEnumerable<DbBackup> Backups() =>
        [DbBackup.MySql(_cfg, _mysql), DbBackup.MariaDb(_cfg, _mariadb), DbBackup.Postgres(_cfg, _postgres)];

    private void RestoreBackup(DbBackup backup)
    {
        Directory.CreateDirectory(backup.Dir);
        using var dlg = new OpenFileDialog
        {
            Title = L.T($"Restaurar copia de {backup.Title}"), InitialDirectory = backup.Dir,
            Filter = L.T("Copias de Servix (*.zip)|*.zip"),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string[] dbs;
        try { dbs = DbBackup.Contents(dlg.FileName); }
        catch (Exception ex) { Log(ex.Message); return; }
        if (dbs.Length == 0) { Log(L.T("Esa copia no contiene bases de datos.")); return; }
        if (MessageBox.Show(this,
                L.T($"Se reemplazarán estas bases de datos con el contenido de la copia:\n\n{string.Join(", ", dbs)}\n\n¿Continuar?"),
                L.T($"Restaurar copia de {backup.Title}"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        Run(() => backup.RestoreAsync(dlg.FileName, Log), backup.Service);
    }

    /// <summary>Hace las copias automáticas de las bases de datos cuando tocan (se llama cada minuto).</summary>
    private void CheckBackup()
    {
        if (_busy) return;
        foreach (var b in Backups())
            if (b.Service.Enabled && b.Service.IsRunning && b.IsDue(_cfg))
                _ = b.RunAsync(_cfg, m => BeginInvoke(() => Log(m)));
    }

    /// <summary>Submenú "Copias de seguridad" de MySQL, MariaDB o PostgreSQL.</summary>
    private ToolStripMenuItem BackupMenu(DbBackup backup, bool idle) => Sub(L.T("Copias de seguridad"), b =>
    {
        b.Add(Act(L.T("Hacer copia ahora"), () => _ = backup.RunAsync(_cfg, Log), backup.Service.IsRunning));
        b.Add(Act(L.T("Restaurar copia..."), () => RestoreBackup(backup), idle && backup.Service.IsRunning));
        b.Add(Act(L.T("Abrir carpeta de copias"), () => { Directory.CreateDirectory(backup.Dir); Proc.Open(backup.Dir); }));
        var last = backup.List().FirstOrDefault();
        b.Add(Sep());
        b.Add(new ToolStripMenuItem(last == null ? L.T("Todavía no hay copias")
            : L.T($"Última: {last.LastWriteTime:g}")) { Enabled = false });
        b.Add(new ToolStripMenuItem(_cfg.MySqlBackupEnabled
            ? L.T($"Automáticas cada {_cfg.MySqlBackupHours} h (se guardan {_cfg.MySqlBackupKeep})")
            : L.T("Copias automáticas desactivadas")) { Enabled = false });
    });

    /// <summary>Opciones de plantilla: editarla, restaurarla y personalizar un sitio concreto.</summary>
    private void AddTemplateItems(ToolStripItemCollection m, bool apache)
    {
        var server = apache ? (Service)_apache : _nginx;
        m.Add(Sep());
        m.Add(Act(L.T("Editar plantilla de sitios..."), () =>
        {
            SiteTemplates.Ensure();
            OpenFile(apache ? SiteTemplates.ApacheFile : SiteTemplates.NginxFile, L.T("La plantilla"));
            Log(L.T($"Al guardar la plantilla, pulsa Recargar en {server.Name} para aplicarla."));
        }));
        m.Add(Sub(L.T("Personalizar un sitio"), sm =>
        {
            foreach (var site in VirtualHosts.Scan(_cfg))
            {
                bool custom = SiteTemplates.IsCustom(apache, site.Host);
                var item = Act(custom ? L.T($"{site.Host}  (personalizado)") : site.Host, () =>
                {
                    var file = SiteTemplates.Customize(_cfg, site, apache, _nginx.Dir);
                    if (!custom) Log(L.T($"{site.Host}: ahora usa su propia configuración ({file}). Edítala y pulsa Recargar."));
                    OpenFile(file, L.T("La configuración del sitio"));
                });
                item.Checked = custom;
                sm.Add(item);
            }
            if (sm.Count == 0) sm.Add(new ToolStripMenuItem(L.T("(vacío)")) { Enabled = false });
        }));
        m.Add(Act(L.T("Restaurar plantilla original"), () =>
        {
            if (MessageBox.Show(this, L.T("Se perderán los cambios que hiciste en la plantilla de sitios. ¿Continuar?"),
                    L.T("Restaurar plantilla original"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            SiteTemplates.Restore(apache);
            Log(L.T($"Plantilla de {server.Name} restaurada. Pulsa Recargar para aplicarla."));
        }));
    }

    /// <summary>Submenú "Procesos": cada línea del Procfile con encender/apagar/reiniciar/registro.</summary>
    private void FillProcMenu(ToolStripItemCollection m)
    {
        List<ProcDef> procs;
        try { procs = Procfile.Load(Log); }
        catch (Exception ex) { m.Add(new ToolStripMenuItem(ex.Message) { Enabled = false }); procs = []; }

        foreach (var d in procs)
        {
            bool on = Procfile.IsRunning(d.Name);
            var item = Sub(d.Name + (d.AutoRun ? L.T("  (automático)") : ""), pm =>
            {
                pm.Add(new ToolStripMenuItem(d.Command) { Enabled = false });
                pm.Add(Sep());
                if (on) pm.Add(Act(L.T("Detener"), () => Procfile.Stop(d.Name, Log)));
                else pm.Add(Act(L.T("Iniciar"), () => Procfile.Start(d, _cfg, DevPath(), Log)));
                pm.Add(Act(L.T("Reiniciar"), () => { Procfile.Stop(d.Name, Log); Procfile.Start(d, _cfg, DevPath(), Log); }, on));
                pm.Add(Act(L.T("Ver registro"), () => OpenFile(d.LogFile, L.T("El registro del proceso"))));
            });
            item.Checked = on;
            m.Add(item);
        }
        if (procs.Count == 0)
            m.Add(new ToolStripMenuItem(L.T("No hay procesos: agrégalos en el Procfile")) { Enabled = false });
        else
        {
            m.Add(Sep());
            m.Add(Act(L.T("Iniciar todos"), () => { foreach (var d in procs) Procfile.Start(d, _cfg, DevPath(), Log); }));
            m.Add(Act(L.T("Detener todos"), () => Procfile.StopAll()));
        }
        m.Add(Sep());
        m.Add(Act(L.T("Editar Procfile..."), () => { Procfile.EnsureFile(); OpenFile(Procfile.File, L.T("El Procfile")); }));
    }

    /// <summary>Al abrir Servix: enciende los procesos marcados con autorun.</summary>
    private void StartAutoRunProcs()
    {
        try
        {
            foreach (var d in Procfile.Load(Log).Where(d => d.AutoRun)) Procfile.Start(d, _cfg, DevPath(), Log);
        }
        catch (Exception ex) { Log(L.T("Procfile: ") + ex.Message); }
    }

    /// <summary>Cambia la versión de una base de datos y la reinicia si estaba encendida.</summary>
    private void SwitchDbVersion(Service db, Action set)
    {
        set();
        _cfg.Save();
        RefreshCardInfo();
        if (db.IsRunning) Run(async () => { await db.StopAsync(Log); await db.StartAsync(Log); }, db);
    }

    private void CreatePostgresDatabase()
    {
        var name = PromptForm.Ask(this, L.T("Crear base de datos en PostgreSQL"),
            L.T("Se creará con codificación UTF8 y dueño postgres."), validate: PromptForm.ValidName);
        if (name != null) Run(() => Task.FromResult(_postgres.CreateDatabase(name, Log)), _postgres);
    }

    private void OpenCertManager()
    {
        ShowWindow();
        using var dlg = new CertManagerForm(Log, RestartWebServers, () => VirtualHosts.Scan(_cfg).Select(s => s.Host));
        dlg.ShowDialog(this);
    }

    /// <summary>
    /// Carpetas para el PATH de Windows: las mismas de la terminal de Servix, salvo git\usr\bin
    /// (herramientas tipo Linux: ls, find, sort... que no conviene poner en todo Windows).
    /// </summary>
    private string WindowsPathDirs() => string.Join(";", DevPath().Split(';')
        .Where(p => !p.EndsWith(Path.Combine("git", "usr", "bin"), StringComparison.OrdinalIgnoreCase)));

    private void AddToWindowsPath()
    {
        try
        {
            var desired = WindowsPathDirs();
            WinPath.Apply(desired.Split(';'), _cfg.WindowsPath.Split(';'));
            _cfg.WindowsPath = desired;
            _cfg.Save();
            Log(L.T("PATH de Windows: Servix agregado. Las terminales que abras desde ahora ya tienen servix, php, composer, node, mysql..."));
            foreach (var (exe, dir) in WinPath.MachineConflicts(desired.Split(';')))
                Log(L.T($"  Ojo: {exe} también está en el PATH del sistema ({dir}) y ese tiene prioridad sobre el de Servix."));
        }
        catch (Exception ex) { Log(L.T("PATH de Windows: no se pudo cambiar: ") + ex.Message); }
    }

    private void RemoveFromWindowsPath()
    {
        try
        {
            WinPath.Apply([], _cfg.WindowsPath.Split(';'));
            _cfg.WindowsPath = "";
            _cfg.Save();
            Log(L.T("PATH de Windows: Servix quitado (el resto de tu PATH no se tocó)."));
        }
        catch (Exception ex) { Log(L.T("PATH de Windows: no se pudo cambiar: ") + ex.Message); }
    }

    /// <summary>Si Servix está en el PATH y cambió una versión (PHP, Node...), actualiza las carpetas.</summary>
    private void SyncWindowsPath()
    {
        if (_cfg.WindowsPath.Length == 0) return;
        var desired = WindowsPathDirs();
        if (string.Equals(desired, _cfg.WindowsPath, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            WinPath.Apply(desired.Split(';'), _cfg.WindowsPath.Split(';'));
            _cfg.WindowsPath = desired;
            _cfg.Save();
            Log(L.T("PATH de Windows actualizado con las versiones elegidas."));
        }
        catch { /* se reintenta en el próximo cambio */ }
    }

    private void SetShareProvider(string provider)
    {
        _cfg.ShareProvider = provider;
        _cfg.Save();
        if (provider == Share.Ngrok && !Share.NgrokHasToken) AskNgrokToken();
    }

    private void AskNgrokToken()
    {
        var token = PromptForm.Ask(this, L.T("Token de ngrok"),
            L.T("Crea una cuenta gratis en dashboard.ngrok.com y copia aquí tu Authtoken. Se guarda en la configuración de ngrok, no en Servix."),
            validate: v => string.IsNullOrWhiteSpace(v) ? L.T("Pega el token.") : null);
        if (token == null) return;
        try
        {
            var (ok, output) = Share.SetNgrokToken(_cfg, token);
            Log(ok ? L.T("ngrok: token guardado.") : L.T($"ngrok: no se pudo guardar el token: {output.Trim()}"));
            if (ok) { _cfg.ShareProvider = Share.Ngrok; _cfg.Save(); }
        }
        catch (Exception ex) { Log(ex.Message); }
    }

    /// <summary>Puerto del servidor web encendido; si ninguno lo está, enciende Apache (o Nginx).</summary>
    private async Task<int?> EnsureWebServer()
    {
        if (_apache.IsRunning) return _cfg.ApachePort;
        if (_nginx.IsRunning) return _cfg.NginxPort;
        Service web = _apache.Enabled ? _apache : _nginx;
        if (!web.Enabled) return null;
        Log(L.T($"Compartir: encendiendo {web.Name}..."));
        await RunBusy(() => web.StartAsync(Log), web);
        return !web.IsRunning ? null : web == _apache ? _cfg.ApachePort : _cfg.NginxPort;
    }

    private void ShareSite(Site site)
    {
        ShowWindow();
        using var dlg = new ShareForm(site.Host);
        dlg.Shown += async (_, _) =>
        {
            try
            {
                var session = Share.Get(site.Host);
                if (session == null)
                {
                    var port = await EnsureWebServer() ?? throw new InvalidOperationException(L.T("Enciende Apache o Nginx para compartir el sitio."));
                    if (_apache.IsRunning && site.ProxyPort == 0)
                    {
                        // Entrada propia del sitio en Apache: la aplicación ve el dominio público y https.
                        var sharePort = Share.ReserveApachePort(site);
                        await RunBusy(() => _apache.RestartAsync(Log), _apache);
                        try { session = await Share.StartAsync(_cfg, site.Host, sharePort, _cfg.ShareProvider, Log, rewriteHost: false); }
                        catch { Share.ReleaseApachePort(site.Host); throw; }
                    }
                    else
                    {
                        session = await Share.StartAsync(_cfg, site.Host, port, _cfg.ShareProvider, Log);
                    }
                }
                if (!dlg.IsDisposed) dlg.ShowUrl(session.Url!);
            }
            catch (Exception ex)
            {
                Log(ex.Message);
                if (!dlg.IsDisposed) dlg.ShowError(ex.Message);
            }
        };
        dlg.ShowDialog(this);
        if (dlg.StopRequested) Share.Stop(site.Host, Log);
    }

    private void OpenQuickAdd() => OpenQuickAdd(null);

    private void OpenQuickAdd(string[]? autoInstall)
    {
        ShowWindow();
        using var dlg = new QuickAddForm(_cfg, Log, autoInstall);
        dlg.ShowDialog(this);
        if (dlg.Changed) RefreshCardInfo();
        if (dlg.SitesChanged)
        {
            RefreshSites();
            if (_apache.IsRunning || _nginx.IsRunning) _ = RestartWebServers();
            else Log(L.T("Enciende Apache para abrir los sitios nuevos."));
        }
    }

    /// <summary>Reinicia los servidores web que estén encendidos (para aplicar cambios de PHP o sitios).</summary>
    private Task RestartWebServers() => RunBusy(async () =>
    {
        if (_apache.IsRunning) await _apache.RestartAsync(Log);
        if (_nginx.IsRunning) await _nginx.RestartAsync(Log);
    });

    // ───────────────────────────── Menú principal ─────────────────────────────
    private void FillMainMenu(ContextMenuStrip menu)
    {
        menu.Items.Clear();
        bool idle = !_busy;
        var items = menu.Items;

        items.Add(Sub(L.T("Servix"), m =>
        {
            m.Add(Act(L.T("Mostrar ventana"), ShowWindow));
            m.Add(Act(L.T("Abrir carpeta de Servix"), () => Proc.Open(Paths.Root)));
            m.Add(Act(L.T("Ver registros..."), () => OpenLogs()));
            m.Add(Act(L.T("Tareas programadas..."), OpenTasks));
            m.Add(Act(L.T("Abrir carpeta de registros"), () => OpenFile(Paths.Logs, L.T("La carpeta de registros"))));
            m.Add(Sep());
            m.Add(new ToolStripMenuItem(L.T($"Versión {L.Version}")) { Enabled = false });
        }));

        items.Add(Sub("www", m =>
        {
            var url = _cfg.SslEnabled ? "https://{0}" : "http://{0}";
            foreach (var s in VirtualHosts.Scan(_cfg))
                m.Add(Act(s.Host, () => Proc.Open(string.Format(url, s.Host))));
            if (m.Count > 0) m.Add(Sep());
            m.Add(Sub(L.T("Compartir"), sh =>
            {
                foreach (var s in VirtualHosts.Scan(_cfg))
                {
                    var shared = Share.Get(s.Host);
                    var item = Act(shared != null ? L.T($"{s.Host}  (compartido)") : s.Host, () => ShareSite(s));
                    item.Checked = shared != null;
                    sh.Add(item);
                }
                if (sh.Count > 0) sh.Add(Sep());
                var cf = Act(L.T("Con Cloudflare (sin cuenta)"), () => SetShareProvider(Share.Cloudflare));
                cf.Checked = _cfg.ShareProvider != Share.Ngrok;
                var ng = Act(L.T("Con ngrok (necesita token)"), () => SetShareProvider(Share.Ngrok));
                ng.Checked = _cfg.ShareProvider == Share.Ngrok;
                sh.Add(cf);
                sh.Add(ng);
                sh.Add(Act(Share.NgrokHasToken ? L.T("Token de ngrok (configurado)...") : L.T("Token de ngrok..."), AskNgrokToken));
                if (Share.Active.Count > 0)
                {
                    sh.Add(Sep());
                    sh.Add(Act(L.T("Dejar de compartir todo"), () => { foreach (var a in Share.Active) Share.Stop(a.Host, Log); }));
                }
            }));
            m.Add(Act(L.T("Nuevo sitio para un puerto (Node, Vite...)..."), NewProxySite, idle));
            m.Add(Act(L.T("Importar sitio..."), () => ImportSite(), idle));
            m.Add(Act(L.T("Abrir carpeta www"), () => Proc.Open(_cfg.WwwRoot)));
            m.Add(Act(L.T("Recargar sitios"), () => { HostsFile.ForgetDeclined(); _ = RestartWebServers(); }, idle));
        }));

        items.Add(Sub(L.T("Crear proyecto"), m =>
        {
            AppTemplates.Settings set;
            try { set = AppTemplates.Load(); }
            catch (Exception ex) { m.Add(new ToolStripMenuItem(ex.Message) { Enabled = false }); return; }
            foreach (var t in set.Items)
                m.Add(t == null ? Sep() : Act(t.Name + "...", () => CreateProject(t, set), idle));
            m.Add(Sep());
            m.Add(Act(L.T("Desde un repositorio Git..."), CreateFromGit, idle));
            m.Add(Act(L.T("Configurar plantillas..."), () => OpenFile(AppTemplates.ConfFile, L.T("El archivo de plantillas"))));
        }));

        items.Add(Sub(L.T("Herramientas"), m =>
        {
            m.Add(Act(L.T("Quick add (instalar versiones)..."), OpenQuickAdd, idle));
            m.Add(Sep());
            m.Add(Act(L.T("Terminal"), () => OpenTerminal()));
            m.Add(Act(L.T("HeidiSQL (bases de datos)"), OpenDatabase));
            var npp = Path.Combine(_cfg.BinRoot, "notepad++", "notepad++.exe");
            if (File.Exists(npp)) m.Add(Act(L.T("Notepad++"), () => Proc.Open(npp)));
            m.Add(Sep());
            m.Add(Act(L.T("Editar archivo hosts (administrador)"), EditHosts));
            m.Add(Act(L.T("Certificados SSL..."), OpenCertManager));
            m.Add(Sep());
            m.Add(Sub(L.T("PATH de Windows"), pm =>
            {
                bool inPath = _cfg.WindowsPath.Length > 0;
                pm.Add(Act(L.T("Agregar Servix al PATH"), AddToWindowsPath, !inPath, inPath));
                pm.Add(Act(L.T("Quitar Servix del PATH"), RemoveFromWindowsPath, inPath));
                pm.Add(Sep());
                pm.Add(new ToolStripMenuItem(inPath ? L.T("Carpetas agregadas:") : L.T("Se agregarían:")) { Enabled = false });
                foreach (var p in (inPath ? _cfg.WindowsPath : WindowsPathDirs()).Split(';', StringSplitOptions.RemoveEmptyEntries))
                    pm.Add(new ToolStripMenuItem("   " + p) { Enabled = false });
            }));
        }));

        items.Add(Sep());

        if (_apache.Enabled) items.Add(Sub(L.T("Apache"), m =>
        {
            AddStartStop(m, _apache);
            m.Add(Act(L.T("Recargar"), () => Run(() => _apache.RestartAsync(Log), _apache), idle && _apache.IsRunning));
            m.Add(Act(L.T("SSL (https)"), () => _ = ToggleSsl(), idle, _cfg.SslEnabled));
            m.Add(Act(L.T("Certificados SSL..."), OpenCertManager));
            m.Add(VersionMenu(L.T("Versión"), "apache", _cfg.ApacheVersion,
                d => File.Exists(Path.Combine(d, "bin", "httpd.exe")), v =>
                {
                    _cfg.ApacheVersion = v;
                    _cfg.Save();
                    RefreshCardInfo();
                    if (_apache.IsRunning) Run(() => _apache.RestartAsync(Log), _apache);
                }));
            m.Add(Sep());
            m.Add(Act(L.T("Registro de errores"), () => OpenFile(Path.Combine(Paths.Logs, "apache_error.log"), L.T("El registro de Apache"))));
            m.Add(Act(L.T("Carpeta de vhosts propios"), () => { Directory.CreateDirectory(Paths.ApacheCustom); Proc.Open(Paths.ApacheCustom); }));
            AddTemplateItems(m, apache: true);
        }));

        if (_mysql.Enabled) items.Add(Sub(L.T("MySQL"), m =>
        {
            AddStartStop(m, _mysql);
            m.Add(Act(L.T("Crear base de datos..."), CreateDatabaseDialog, idle));
            m.Add(Act(L.T("HeidiSQL"), OpenDatabase));
            m.Add(VersionMenu(L.T("Versión"), "mysql", _cfg.MySqlVersion,
                d => File.Exists(Path.Combine(d, "bin", "mysqld.exe")), v =>
                {
                    _cfg.MySqlVersion = v;
                    _cfg.Save();
                    RefreshCardInfo();
                    if (_mysql.IsRunning) Run(async () => { await _mysql.StopAsync(Log); await _mysql.StartAsync(Log); }, _mysql);
                }));
            m.Add(Sep());
            m.Add(Act(L.T("Registro de errores"), () => OpenFile(Path.Combine(Paths.Logs, "mysql_error.log"), L.T("El registro de MySQL"))));
            m.Add(Act(L.T("Carpeta de datos"), () => OpenFile(_cfg.MySqlDataDir, L.T("La carpeta de datos"))));
            m.Add(Sep());
            m.Add(BackupMenu(DbBackup.MySql(_cfg, _mysql), idle));
        }));

        if (_mailpit.Enabled) items.Add(Sub(L.T("Mailpit"), m =>
        {
            AddStartStop(m, _mailpit);
            m.Add(Act(L.T("Abrir bandeja de correo"), () => _ = OpenMail()));
        }));

        if (_nginx.Enabled) items.Add(Sub(L.T("Nginx"), m =>
        {
            AddStartStop(m, _nginx);
            m.Add(Act(L.T("Recargar"), () => Run(() => _nginx.RestartAsync(Log), _nginx), idle && _nginx.IsRunning));
            m.Add(Sep());
            m.Add(Act(L.T("Registro de errores"), () => OpenFile(Path.Combine(Paths.Logs, "nginx_error.log"), L.T("El registro de Nginx"))));
            m.Add(Act(L.T("Carpeta de configuraciones propias"), () =>
            {
                Directory.CreateDirectory(NginxService.CustomDir);
                Proc.Open(NginxService.CustomDir);
            }));
            AddTemplateItems(m, apache: false);
        }));

        if (_redis.Enabled) items.Add(Sub(L.T("Redis"), m => AddStartStop(m, _redis)));
        if (_mariadb.Enabled) items.Add(Sub("MariaDB", m =>
        {
            AddStartStop(m, _mariadb);
            m.Add(VersionMenu(L.T("Versión"), "mariadb", _cfg.MariaDbVersion,
                d => File.Exists(Path.Combine(d, "bin", "mariadbd.exe")) || File.Exists(Path.Combine(d, "bin", "mysqld.exe")),
                v => SwitchDbVersion(_mariadb, () => _cfg.MariaDbVersion = v)));
            m.Add(Sep());
            m.Add(Act(L.T("Registro de errores"), () => OpenFile(Path.Combine(Paths.Logs, "mariadb_error.log"), L.T("El registro de MariaDB"))));
            m.Add(Act(L.T("Carpeta de datos"), () => OpenFile(MariaDbService.DataDir, L.T("La carpeta de datos"))));
            m.Add(BackupMenu(DbBackup.MariaDb(_cfg, _mariadb), idle));
        }));
        if (_postgres.Enabled) items.Add(Sub("PostgreSQL", m =>
        {
            AddStartStop(m, _postgres);
            m.Add(Act(L.T("Crear base de datos..."), CreatePostgresDatabase, idle && _postgres.IsRunning));
            m.Add(VersionMenu(L.T("Versión"), "postgresql", _cfg.PostgresVersion,
                d => File.Exists(Path.Combine(d, "bin", "postgres.exe")),
                v => SwitchDbVersion(_postgres, () => _cfg.PostgresVersion = v)));
            m.Add(Sep());
            m.Add(Act(L.T("Registro de errores"), () => OpenFile(Path.Combine(Paths.Logs, "postgresql.log"), L.T("El registro de PostgreSQL"))));
            m.Add(Act(L.T("Carpeta de datos"), () => OpenFile(_postgres.DataDir, L.T("La carpeta de datos"))));
            m.Add(BackupMenu(DbBackup.Postgres(_cfg, _postgres), idle));
        }));
        if (_mongo.Enabled) items.Add(Sub("MongoDB", m =>
        {
            AddStartStop(m, _mongo);
            m.Add(VersionMenu(L.T("Versión"), "mongodb", _cfg.MongoVersion,
                d => File.Exists(Path.Combine(d, "bin", "mongod.exe")),
                v => SwitchDbVersion(_mongo, () => _cfg.MongoVersion = v)));
            m.Add(Sep());
            m.Add(Act(L.T("Registro"), () => OpenFile(Path.Combine(Paths.Logs, "mongodb.log"), L.T("El registro de MongoDB"))));
            m.Add(Act(L.T("Carpeta de datos"), () => OpenFile(MongoService.DataDir, L.T("La carpeta de datos"))));
        }));
        if (_memcached.Enabled) items.Add(Sub(L.T("Memcached"), m => AddStartStop(m, _memcached)));

        items.Add(Sep());

        items.Add(Sub(L.T("Node.js"), m =>
        {
            m.Add(VersionMenu(L.T("Versión"), "nodejs", _cfg.NodeVersion,
                d => File.Exists(Path.Combine(d, "node.exe")), v =>
                {
                    _cfg.NodeVersion = v;
                    _cfg.Save();
                    SyncWindowsPath();
                    Log(L.T($"Node.js: la terminal usará {v ?? L.T("la versión más nueva")}."));
                }));
            m.Add(Act(L.T("Abrir carpeta"), () => OpenFile(Path.Combine(_cfg.BinRoot, "nodejs"), L.T("La carpeta de Node.js"))));
        }));

        items.Add(Sub(L.T("PHP"), m =>
        {
            m.Add(VersionMenu(L.T("Versión"), "php", _cfg.PhpVersion, Versions.IsApachePhp, v =>
            {
                if (v != null) _ = ChangePhp(v);
            }, allowNewest: false));
            m.Add(Sub(L.T("Extensiones"), ext =>
            {
                if (_apache.PhpDir == null) return;
                foreach (var (name, on) in PhpExtensions.List(_apache.PhpDir))
                    ext.Add(Act(name, () => ToggleExtension(name, !on), idle, on));
            }));
            m.Add(Sub("Xdebug", x => { if (_apache.PhpDir is string d) FillXdebugMenu(x, d); }));
            m.Add(Sep());
            m.Add(Act(L.T("Editar php.ini"), () =>
            {
                if (_apache.PhpDir is string d) OpenFile(Path.Combine(d, "php.ini"), "php.ini");
            }));
            m.Add(Act(L.T("Registro de errores de PHP"), () => OpenLogs(Path.GetFullPath(Path.Combine(Paths.Tmp, "php_errors.log")))));
            m.Add(Act(L.T("Abrir carpeta"), () => { if (_apache.PhpDir is string d) Proc.Open(d); }));
        }));

        items.Add(Sub(L.T("Python"), m =>
        {
            m.Add(VersionMenu(L.T("Versión"), "python", _cfg.PythonVersion,
                d => File.Exists(Path.Combine(d, "python.exe")), v =>
                {
                    _cfg.PythonVersion = v;
                    _cfg.Save();
                    SyncWindowsPath();
                    Log(L.T($"Python: la terminal usará {v ?? L.T("la versión más nueva")}."));
                }));
            m.Add(Act(L.T("Abrir carpeta"), () => OpenFile(Path.Combine(_cfg.BinRoot, "python"), L.T("La carpeta de Python"))));
        }));

        foreach (var (title, kind, exe, get, set) in new (string, string, string, Func<string?>, Action<string?>)[]
        {
            ("Ruby", "ruby", Path.Combine("bin", "ruby.exe"), () => _cfg.RubyVersion, v => _cfg.RubyVersion = v),
            ("Go", "go", Path.Combine("bin", "go.exe"), () => _cfg.GoVersion, v => _cfg.GoVersion = v),
        })
        {
            if (Versions.List(_cfg.BinRoot, kind, d => File.Exists(Path.Combine(d, exe))).Length == 0) continue;
            items.Add(Sub(title, m =>
            {
                m.Add(VersionMenu(L.T("Versión"), kind, get(), d => File.Exists(Path.Combine(d, exe)), v =>
                {
                    set(v);
                    _cfg.Save();
                    SyncWindowsPath();
                    Log(L.T($"{title}: la terminal usará {v ?? L.T("la versión más nueva")}."));
                }));
                m.Add(Act(L.T("Abrir carpeta"), () => OpenFile(Path.Combine(_cfg.BinRoot, kind), title)));
            }));
        }

        items.Add(Sub(L.T("Procesos"), FillProcMenu));

        items.Add(Sep());
        bool anyOn = _services.Any(s => s.IsRunning);
        items.Add(Act(anyOn ? L.T("Detener todo") : L.T("Iniciar todo"), () => _ = ToggleAll(), idle));
        items.Add(Act(L.T("Preferencias..."), () => { ShowWindow(); _ = OpenPreferences(); }, idle));
        items.Add(Act(L.T("Buscar actualizaciones"), () => { ShowWindow(); _ = CheckUpdates(manual: true); }));
        items.Add(Act(L.T("Salir"), () => _ = ExitApp()));
    }

    private void AddStartStop(ToolStripItemCollection m, Service s)
    {
        bool on = s.IsRunning;
        m.Add(Act(on ? L.T($"Detener {s.Name}") : L.T($"Iniciar {s.Name}"),
            () => Run(() => on ? s.StopAsync(Log) : s.StartAsync(Log), s), !_busy));
        m.Add(new ToolStripMenuItem(s.Version.StartsWith('(')
            ? L.T("No instalado (usa Quick add)")
            : L.T($"v{Versions.Number(s.Version)} · puerto {s.PortText}")) { Enabled = false });
        m.Add(Sep());
    }

    /// <summary>Submenú con las versiones instaladas en bin\&lt;kind&gt;; la elegida lleva ✓.</summary>
    private ToolStripMenuItem VersionMenu(string text, string kind, string? chosen, Func<string, bool> valid,
        Action<string?> select, bool allowNewest = true)
    {
        var all = Versions.List(_cfg.BinRoot, kind, valid);
        var current = Versions.Resolve(_cfg.BinRoot, kind, chosen, valid) is string p ? Path.GetFileName(p) : null;
        return Sub(text, m =>
        {
            if (allowNewest)
            {
                m.Add(Act(L.T("La más nueva"), () => select(null), !_busy, string.IsNullOrEmpty(chosen) || !all.Contains(chosen)));
                if (all.Length > 0) m.Add(Sep());
            }
            foreach (var v in all)
                m.Add(Act(v, () => select(v), !_busy, allowNewest ? v == chosen : v == current));
        }, all.Length > 0);
    }

    // ───────────────────────────── Acciones ─────────────────────────────
    private void FillXdebugMenu(ToolStripItemCollection m, string dir, bool projects = true)
    {
        bool idle = !_busy;
        var php = Versions.Number(Path.GetFileName(dir));
        if (!Xdebug.IsInstalled(dir))
        {
            m.Add(Act(L.T($"Instalar Xdebug para PHP {php}"), () => _ = InstallXdebug(dir), idle));
            return;
        }
        bool on = Xdebug.IsEnabled(dir);
        m.Add(Act(L.T($"Activado (PHP {php})"), () => SetXdebug(dir, !on), idle, on));
        if (!projects) return;
        m.Add(Sep());
        m.Add(Sub(L.T("Preparar VS Code en un proyecto"), p =>
        {
            var projects = Directory.Exists(_cfg.WwwRoot)
                ? Directory.GetDirectories(_cfg.WwwRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToArray()
                : [];
            foreach (var d in projects)
                p.Add(Act(Path.GetFileName(d), () => PrepareVsCode(d)));
        }));
    }

    private Task InstallXdebug(string dir) => RunBusy(async () =>
    {
        var v = await Xdebug.InstallAsync(dir, Log);
        Log(L.T($"Xdebug {v} instalado."));
        Xdebug.Set(dir, true);
        Log(L.T($"Xdebug activado: tu editor puede escuchar en el puerto {Xdebug.Port} (Menú → PHP → Xdebug → Preparar VS Code)."));
        if (_apache.IsRunning) await _apache.RestartAsync(Log);
        if (_nginx.IsRunning) await _nginx.RestartAsync(Log);
    });

    private void SetXdebug(string dir, bool enable)
    {
        try
        {
            Xdebug.Set(dir, enable);
            Log(enable
                ? L.T($"Xdebug activado: tu editor puede escuchar en el puerto {Xdebug.Port}. Mientras esté activado, PHP va más lento.")
                : L.T("Xdebug desactivado."));
            if (_apache.IsRunning || _nginx.IsRunning) _ = RestartWebServers();
        }
        catch (Exception ex) { Log(L.T("PHP: ") + ex.Message); }
    }

    private void PrepareVsCode(string project)
    {
        try
        {
            var name = Path.GetFileName(project);
            Log(Xdebug.WriteVsCodeLaunch(project)
                ? L.T($"{name}: se creó .vscode\\launch.json. En VS Code instala la extensión “PHP Debug”, pulsa F5 y recarga la página.")
                : L.T($"{name}: .vscode\\launch.json ya tenía la configuración de Xdebug."));
        }
        catch (Exception ex) { Log(L.T("No se pudo preparar VS Code: ") + ex.Message); }
    }

    private void ToggleExtension(string name, bool enable)
    {
        if (_apache.PhpDir is not string dir) return;
        try
        {
            PhpExtensions.Set(dir, name, enable);
            Log(L.T($"PHP: extensión {name} {(enable ? L.T("activada") : L.T("desactivada"))}."));
            if (_apache.IsRunning || _nginx.IsRunning) _ = RestartWebServers();
        }
        catch (Exception ex) { Log(L.T("PHP: ") + ex.Message); }
    }

    private void EditHosts()
    {
        var hosts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
        try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{hosts}\"") { UseShellExecute = true, Verb = "runas" }); }
        catch (System.ComponentModel.Win32Exception) { Log(L.T("Permiso cancelado: no se abrió el archivo hosts.")); }
    }

    private void CreateDatabaseDialog()
    {
        var name = PromptForm.Ask(this, L.T("Crear base de datos"),
            L.T("Se creará en MySQL con utf8mb4 (sirve para WordPress, Laravel y la mayoría de proyectos)."),
            validate: PromptForm.ValidName);
        if (name == null) return;
        Run(async () =>
        {
            if (!_mysql.IsRunning) await _mysql.StartAsync(Log);
            _mysql.CreateDatabase(name, Log);
        }, _mysql);
    }

    private void CreateProject(AppTemplate t, AppTemplates.Settings set)
    {
        var name = PromptForm.Ask(this, L.T($"Nuevo proyecto {t.Name}"),
            L.T($"Se creará en {_cfg.WwwRoot} y se abrirá como http://{_cfg.SiteHost(L.T("nombre"))}"),
            validate: v => PromptForm.ValidName(v)
                ?? (Directory.Exists(ProjectCreator.DirFor(_cfg, v)) ? L.T("Ya existe una carpeta con ese nombre en www.") : null));
        if (name == null) return;
        var url = $"{(_cfg.SslEnabled ? "https" : "http")}://{_cfg.SiteHost(name)}";

        if (t.IsBlank)
        {
            ProjectCreator.CreateBlank(_cfg, name);
            Log(L.T($"Proyecto '{name}' creado."));
            Run(async () =>
            {
                if (set.AutoCreateDatabase) await ProjectCreator.EnsureDatabase(_mysql, name, Log);
                BeginInvoke(() => _ = FinishProject(url));
            });
            return;
        }

        if (t.IsComposer)
        {
            var composer = Path.Combine(_cfg.BinRoot, "composer");
            if (!Directory.Exists(composer)) { Log(L.T("No se encontró Composer en bin\\composer.")); return; }
            var command = t.Source.Contains("%s") ? t.Source.Replace("%s", $"\"{name}\"") : $"{t.Source} \"{name}\"";
            var psi = new ProcessStartInfo("cmd.exe",
                $"/k title Servix - {t.Name} {name} && {command} && " +
                L.T($"echo. && echo Listo. Vuelve a Servix y pulsa \"Recargar sitios\"; luego abre {url}"))
            {
                UseShellExecute = false,
                WorkingDirectory = _cfg.WwwRoot,
            };
            psi.Environment["PATH"] = DevPath() + ";" + Environment.GetEnvironmentVariable("PATH");
            Process.Start(psi);
            Log(L.T($"{t.Name}: creando '{name}' con Composer en una ventana aparte. Al terminar, pulsa \"Recargar sitios\"."));
            if (set.AutoCreateDatabase) Run(() => ProjectCreator.EnsureDatabase(_mysql, name, Log));
            return;
        }

        Run(async () =>
        {
            try
            {
                bool wordpress = await AppTemplates.Extract(t, _cfg, name, set.Cached, Log);
                if (wordpress || set.AutoCreateDatabase)
                    if (!await ProjectCreator.EnsureDatabase(_mysql, name, Log)) return;
                if (wordpress) ProjectCreator.ConfigureWordPress(_cfg, ProjectCreator.DirFor(_cfg, name), name, Log);
                else Log(L.T($"Proyecto '{name}' creado."));
                BeginInvoke(() => _ = FinishProject(url, wordpress ? "/wp-admin/install.php" : "/"));
            }
            catch (Exception ex) { Log($"{t.Name}: {ex.Message}"); }
        });
    }

    /// <summary>Recarga los servidores web para que el nuevo sitio .test exista y lo abre.</summary>
    private void CreateFromGit()
    {
        var repo = PromptForm.Ask(this, L.T("Proyecto desde Git"),
            L.T("Dirección del repositorio. Se clonará en www, se instalarán sus dependencias (Composer, npm) y, si es Laravel, se preparará su .env."),
            validate: GitProjects.ValidateUrl);
        if (repo == null) return;
        var name = PromptForm.Ask(this, L.T("Proyecto desde Git"),
            L.T($"Nombre de la carpeta (el sitio será http://{_cfg.SiteHost(L.T("nombre"))}):"), GitProjects.SuggestName(repo),
            v => PromptForm.ValidName(v)
                 ?? (Directory.Exists(ProjectCreator.DirFor(_cfg, v)) ? L.T("Ya existe una carpeta con ese nombre en www.") : null));
        if (name == null) return;
        var url = $"{(_cfg.SslEnabled ? "https" : "http")}://{_cfg.SiteHost(name)}";
        var devPath = DevPath();
        Run(async () =>
        {
            if (await GitProjects.CreateAsync(_cfg, repo, name, devPath, () => ProjectCreator.EnsureDatabase(_mysql, name, Log), Log))
            {
                Log(L.T($"Proyecto '{name}' listo."));
                BeginInvoke(() => _ = FinishProject(url));
            }
        });
    }

    private async Task FinishProject(string url, string path = "/")
    {
        // Se llama al final de la tarea que creó el proyecto, que aún figura como en curso: sin esperar,
        // RestartWebServers se descartaba y el dominio nuevo no llegaba al archivo hosts.
        while (_busy) await Task.Delay(100);
        RefreshSites();
        if (_apache.IsRunning || _nginx.IsRunning) await RestartWebServers();
        else Log(L.T("Enciende Apache para abrir el proyecto."));
        await HostsFile.Pending; // el dominio nuevo tiene que estar en hosts antes de abrirlo
        var host = new Uri(url).Host;
        if (!HostsFile.Resolves(host)) Log(L.T($"{host} no está en el archivo hosts: no se abre el navegador."));
        else if (_apache.IsRunning || _nginx.IsRunning) Proc.Open(url + path);
    }
}
