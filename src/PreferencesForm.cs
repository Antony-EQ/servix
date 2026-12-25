namespace Servix;

/// <summary>Ventana de preferencias. Trabaja sobre una copia; el resultado queda en <see cref="Result"/>.</summary>
public class PreferencesForm : Form
{
    public Config Result { get; }

    /// <summary>El usuario pidió importar desde Laragon (la ventana se cierra con DialogResult.Yes).</summary>
    public bool ImportRequested { get; private set; }

    private const int CardW = 590;
    private const int InnerW = CardW - 40;

    // General
    private readonly ToggleSwitch _swWindows = new();
    private readonly ToggleSwitch _swMinimized = new();
    private readonly ToggleSwitch _swStartAll = new();
    private readonly ToggleSwitch _swBackup = new();
    private readonly ModernInput _numBackupHours = new(110) { Numeric = true };
    private readonly ModernInput _numBackupKeep = new(110) { Numeric = true };
    private readonly ToggleSwitch _swTray = new();
    private readonly ModernInput _txtWww = new(250);
    private readonly ModernInput _txtData = new(250);
    private readonly ModernInput _txtBin = new(250);
    private readonly ModernInput _txtSuffix = new(220);
    private readonly ModernSelect _selTerminal = new(220);
    private readonly ModernSelect _selLanguage = new(220);
    private readonly ModernSelect _selTheme = new(220);
    private readonly ToggleSwitch _swHotkey = new();
    private readonly ToggleSwitch _swUpdates = new();
    private readonly ToggleSwitch _swWatch = new();

    // Servicios
    private readonly ModernSelect _selApache = new(220);
    private readonly ModernInput _numApache = new(110) { Numeric = true };
    private readonly ModernInput _numSsl = new(110) { Numeric = true };
    private readonly ModernSelect _selMySql = new(220);
    private readonly ModernInput _numMySql = new(110) { Numeric = true };
    private readonly ModernInput _txtPw = new(220);
    private readonly ModernInput _numSmtp = new(110) { Numeric = true };
    private readonly ModernInput _numWeb = new(110) { Numeric = true };
    private readonly ToggleSwitch _swApache = new(), _swMySql = new(), _swMailpit = new(),
        _swNginx = new(), _swRedis = new(), _swMemcached = new(), _swMariaDb = new(), _swPostgres = new(), _swMongo = new();
    private readonly ModernSelect _selMariaDb = new(220), _selPostgres = new(220), _selMongo = new(220);
    private readonly ModernInput _numMariaDb = new(110) { Numeric = true };
    private readonly ModernInput _numPostgres = new(110) { Numeric = true };
    private readonly ModernInput _numMongo = new(110) { Numeric = true };
    private readonly ModernInput _numNginx = new(110) { Numeric = true };
    private readonly ModernInput _numNginxSsl = new(110) { Numeric = true };
    private readonly ModernInput _numRedis = new(110) { Numeric = true };
    private readonly ModernInput _numMemcached = new(110) { Numeric = true };

    private readonly Label _error = new()
    {
        AutoSize = true, ForeColor = Theme.Danger, Font = Theme.Body, Margin = new Padding(0, 10, 0, 0),
    };
    private readonly List<(NavItem Nav, Control Page)> _pages = [];

    private static readonly (string Key, string Label)[] Terminals =
        [("auto", L.T("Automático")), ("cmder", L.T("Cmder")), ("wt", L.T("Windows Terminal")), ("cmd", L.T("Símbolo del sistema"))];

    public PreferencesForm(Config current)
    {
        Result = current.Clone();

        Text = L.T("Preferencias");
        Font = Theme.Body;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(880, 640);
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); } };
        Icon = Theme.AppIcon();
        _txtPw.Box.UseSystemPasswordChar = true;
        foreach (var t in Terminals) _selTerminal.Options.Add(t);
        foreach (var l in L.Languages) _selLanguage.Options.Add(l);
        _selTheme.Options.AddRange([("auto", L.T("Automático (el de Windows)")), ("light", L.T("Claro")), ("dark", L.T("Oscuro"))]);

        BuildUi();
        LoadValues();
        Select(0);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WindowStyle.Apply(this);
    }

    // ───────────────────────────── Estructura ─────────────────────────────
    private void BuildUi()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = Theme.Bg };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));

        // Menú lateral
        var nav = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            Padding = new Padding(22, 22, 12, 0),
        };
        nav.Controls.Add(new Label
        {
            Text = L.T("Preferencias"), AutoSize = true, Font = new Font("Segoe UI Semibold", 14f), ForeColor = Theme.Text,
            Margin = new Padding(4, 0, 0, 18),
        });

        var content = new Panel { Dock = DockStyle.Fill };
        AddPage(nav, content, L.T("General"), Theme.GSettings, BuildGeneral());
        AddPage(nav, content, L.T("Servicios y puertos"), Theme.GDatabase, BuildServices());

        // Barra inferior
        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(24, 14, 24, 14) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Paint += (_, e) => { using var p = new Pen(Theme.Border); e.Graphics.DrawLine(p, 0, 0, bottom.Width, 0); };
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        var cancel = new ModernButton(L.T("Cancelar"), "");
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        var save = new ModernButton(L.T("Guardar cambios"), Theme.GCheck, primary: true) { Margin = Padding.Empty };
        save.Click += (_, _) => { if (Commit()) { DialogResult = DialogResult.OK; Close(); } };
        buttons.Controls.AddRange([cancel, save]);
        bottom.Controls.Add(_error, 0, 0);
        bottom.Controls.Add(buttons, 1, 0);

        root.Controls.Add(nav, 0, 0);
        root.Controls.Add(content, 1, 0);
        root.Controls.Add(bottom, 0, 1);
        root.SetColumnSpan(bottom, 2);
        Controls.Add(root);
    }

    private void AddPage(FlowLayoutPanel nav, Panel content, string title, string glyph, Control page)
    {
        var item = new NavItem(title, glyph);
        int index = _pages.Count;
        item.Click += (_, _) => Select(index);
        nav.Controls.Add(item);
        page.Dock = DockStyle.Fill;
        page.Visible = false;
        content.Controls.Add(page);
        _pages.Add((item, page));
    }

    private void Select(int index)
    {
        for (int i = 0; i < _pages.Count; i++)
        {
            _pages[i].Nav.Selected = i == index;
            _pages[i].Page.Visible = i == index;
        }
    }

    private static FlowLayoutPanel Page(string title, string subtitle)
    {
        var page = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
            Padding = new Padding(8, 22, 20, 20),
        };
        page.Controls.Add(new Label
        {
            Text = title, AutoSize = true, Font = new Font("Segoe UI Semibold", 13f), ForeColor = Theme.Text,
            Margin = new Padding(0, 0, 0, 2),
        });
        page.Controls.Add(new Label
        {
            Text = subtitle, AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 0, 0, 16),
        });
        return page;
    }

    /// <summary>
    /// Espacio al final de la página: el desplazamiento de un FlowLayoutPanel no cuenta el relleno inferior
    /// ni el margen del último control, y sin esto la última tarjeta queda cortada por el pie.
    /// </summary>
    private static Control EndSpacer() => new Panel { Size = new Size(CardW, 24), Margin = Padding.Empty };

    private static CardPanel Card(string title, params Control[] rows)
    {
        var card = new CardPanel
        {
            Width = CardW, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(20, 16, 20, 6), Margin = new Padding(0, 0, 0, 14),
        };
        var stack = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty,
            Location = new Point(20, 16),
        };
        stack.Controls.Add(new Label
        {
            Text = title.ToUpperInvariant(), AutoSize = true, Font = new Font("Segoe UI Semibold", 8.5f),
            ForeColor = Theme.Muted, Margin = new Padding(0, 0, 0, 4),
        });
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0) stack.Controls.Add(new Panel { Size = new Size(InnerW, 1), BackColor = Theme.Subtle, Margin = Padding.Empty });
            stack.Controls.Add(rows[i]);
        }
        card.Controls.Add(stack);
        return card;
    }

    private static Control Row(string title, string? description, Control control)
    {
        // Distribución manual: textos a la izquierda, control pegado al borde derecho y centrado en vertical.
        var labels = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty,
        };
        labels.Controls.Add(new Label { Text = title, AutoSize = true, ForeColor = Theme.Text, Margin = Padding.Empty });
        if (description != null)
            labels.Controls.Add(new Label
            {
                Text = description, AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small,
                MaximumSize = new Size(InnerW - control.Width - 24, 0), Margin = new Padding(0, 2, 0, 0),
            });

        var labelSize = labels.GetPreferredSize(Size.Empty);
        int height = Math.Max(labelSize.Height, control.Height) + 20;
        var row = new Panel { Size = new Size(InnerW, height), Margin = Padding.Empty };
        labels.Location = new Point(0, (height - labelSize.Height) / 2);
        control.Location = new Point(InnerW - control.Width, (height - control.Height) / 2);
        control.Margin = Padding.Empty;
        row.Controls.Add(labels);
        row.Controls.Add(control);
        return row;
    }

    private Control FolderPicker(ModernInput input, string description)
    {
        var browse = new ModernButton("", Theme.GFolder) { Height = 36, Margin = new Padding(6, 0, 0, 0) };
        // Tamaño explícito: un FlowLayoutPanel con AutoSize aún no conoce su tamaño al armar la fila.
        var panel = new FlowLayoutPanel
        {
            WrapContents = false, Margin = Padding.Empty, Size = new Size(input.Width + 6 + browse.Width, 36),
        };
        input.Margin = Padding.Empty;
        browse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = description, UseDescriptionForTitle = true };
            if (Directory.Exists(input.Text)) dlg.InitialDirectory = input.Text;
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                input.Text = dlg.SelectedPath;
                if (input == _txtBin) FillVersions();
            }
        };
        panel.Controls.AddRange([input, browse]);
        return panel;
    }

    // ───────────────────────────── Páginas ─────────────────────────────
    private Control BuildGeneral()
    {
        var page = Page(L.T("General"), L.T("Cómo arranca Servix y dónde están tus archivos."));
        page.Controls.Add(Card(L.T("Inicio"),
            Row(L.T("Iniciar con Windows"), L.T("Servix se abre al encender la PC."), _swWindows),
            Row(L.T("Iniciar minimizado"), L.T("Solo aparece el icono junto al reloj."), _swMinimized),
            Row(L.T("Encender todos los servicios al abrir"), L.T("Apache, MySQL y Mailpit arrancan solos."), _swStartAll),
            Row(L.T("Seguir en segundo plano al cerrar"), L.T("La X oculta la ventana en lugar de salir."), _swTray),
            Row(L.T("Vigilar servicios"), L.T("Si un servicio se cierra solo, avisa y lo vuelve a encender."), _swWatch),
            Row(L.T("Buscar actualizaciones"), L.T("Avisa cuando hay una versión nueva de Servix en GitHub."), _swUpdates),
            Row(L.T("Idioma"), L.T("Idioma de la interfaz."), _selLanguage),
            Row(L.T("Tema"), L.T("Claro, oscuro o el mismo que Windows. Servix se reinicia para aplicarlo."), _selTheme)));
        page.Controls.Add(Card(L.T("Carpetas"),
            Row(L.T("Proyectos (www)"), L.T("Cada carpeta se vuelve un sitio."), FolderPicker(_txtWww, L.T("Carpeta de proyectos"))),
            Row(L.T("Datos de MySQL"), L.T("Donde se guardan tus bases de datos."), FolderPicker(_txtData, L.T("Carpeta de datos de MySQL"))),
            Row(L.T("Programas (bin)"), L.T("Contiene apache, php, mysql, mailpit..."), FolderPicker(_txtBin, L.T("Carpeta bin")))));
        page.Controls.Add(Card(L.T("Sitios y terminal"),
            Row(L.T("Dominio de los sitios"), L.T("{nombre} es el nombre de la carpeta. Ej.: {nombre}.test, {nombre}.dev.com"), _txtSuffix),
            Row(L.T("Terminal"), L.T("La que se abre con el botón Terminal."), _selTerminal),
            Row(L.T("Atajo de teclado"), L.T("Ctrl + la tecla a la izquierda del 1 abre o esconde la terminal desde cualquier programa (en VS Code y otros editores se respeta su propio atajo)."), _swHotkey)));
        if (LaragonImporter.Exists(LaragonImporter.DefaultSource))
        {
            var import = new ModernButton(L.T("Importar"), Theme.GFolder) { Height = 36 };
            import.Click += (_, _) => { ImportRequested = true; DialogResult = DialogResult.Yes; Close(); };
            page.Controls.Add(Card(L.T("Laragon"),
                Row(L.T("Importar desde Laragon"),
                    L.T($"Copia programas, proyectos y bases de datos de {LaragonImporter.DefaultSource} a {Paths.Root}. ") +
                    L.T("Laragon no se modifica."), import)));
        }
        page.Controls.Add(EndSpacer());
        _txtBin.Box.Leave += (_, _) => FillVersions();
        return page;
    }

    private Control BuildServices()
    {
        var page = Page(L.T("Servicios y puertos"), L.T("Activa los servicios que uses y elige sus puertos."));
        page.Controls.Add(Card(L.T("Apache"),
            Row(L.T("Habilitado"), L.T("Servidor web principal (PHP como módulo)."), _swApache),
            Row(L.T("Versión"), null, _selApache),
            Row(L.T("Puerto HTTP"), L.T("Normalmente 80."), _numApache),
            Row(L.T("Puerto HTTPS (SSL)"), L.T("Normalmente 443. Se usa con el candado activado."), _numSsl)));
        page.Controls.Add(Card(L.T("MySQL"),
            Row(L.T("Habilitado"), null, _swMySql),
            Row(L.T("Versión"), null, _selMySql),
            Row(L.T("Puerto"), L.T("Normalmente 3306."), _numMySql),
            Row(L.T("Contraseña de root"), L.T("Solo se usa para apagar MySQL de forma limpia."), _txtPw),
            Row(L.T("Copias automáticas"), L.T("Guarda las bases de datos de MySQL, MariaDB y PostgreSQL en la carpeta backups mientras están encendidas."), _swBackup),
            Row(L.T("Cada cuántas horas"), L.T("Normalmente 8."), _numBackupHours),
            Row(L.T("Copias que se guardan"), L.T("Las más antiguas se borran solas."), _numBackupKeep)));
        page.Controls.Add(Card(L.T("Mailpit"),
            Row(L.T("Habilitado"), L.T("Atrapa los correos que envía PHP."), _swMailpit),
            Row(L.T("Puerto SMTP"), L.T("Adonde PHP envía los correos (1025)."), _numSmtp),
            Row(L.T("Puerto web"), L.T("Bandeja de entrada en el navegador (8025)."), _numWeb)));
        page.Controls.Add(Card(L.T("Nginx"),
            Row(L.T("Habilitado"), L.T("Servidor web alternativo; puede funcionar junto a Apache."), _swNginx),
            Row(L.T("Puerto HTTP"), L.T("Normalmente 8080 (80 lo usa Apache)."), _numNginx),
            Row(L.T("Puerto HTTPS (SSL)"), L.T("Normalmente 8443. Se usa con el candado activado."), _numNginxSsl)));
        page.Controls.Add(Card(L.T("Redis"),
            Row(L.T("Habilitado"), L.T("Caché y colas en memoria (sesiones, Laravel queues)."), _swRedis),
            Row(L.T("Puerto"), L.T("Normalmente 6379."), _numRedis)));
        page.Controls.Add(Card(L.T("Memcached"),
            Row(L.T("Habilitado"), L.T("Caché en memoria."), _swMemcached),
            Row(L.T("Puerto"), L.T("Normalmente 11211."), _numMemcached)));
        page.Controls.Add(Card("MariaDB",
            Row(L.T("Habilitado"), L.T("Alternativa a MySQL; puede funcionar al mismo tiempo."), _swMariaDb),
            Row(L.T("Versión"), null, _selMariaDb),
            Row(L.T("Puerto"), L.T("Normalmente 3307 (3306 lo usa MySQL)."), _numMariaDb)));
        page.Controls.Add(Card("PostgreSQL",
            Row(L.T("Habilitado"), L.T("Usuario postgres, sin contraseña (solo accesible desde tu PC)."), _swPostgres),
            Row(L.T("Versión"), null, _selPostgres),
            Row(L.T("Puerto"), L.T("Normalmente 5433, para no chocar con un PostgreSQL instalado en Windows (5432)."), _numPostgres)));
        page.Controls.Add(Card("MongoDB",
            Row(L.T("Habilitado"), L.T("Base de datos de documentos."), _swMongo),
            Row(L.T("Versión"), null, _selMongo),
            Row(L.T("Puerto"), L.T("Normalmente 27017."), _numMongo)));
        page.Controls.Add(EndSpacer());
        return page;
    }

    // ───────────────────────────── Datos ─────────────────────────────
    private void FillVersions()
    {
        static void Fill(ModernSelect sel, string[] items, string? selected)
        {
            sel.Options.Clear();
            sel.Options.Add(("", L.T("La más nueva")));
            foreach (var i in items) sel.Options.Add((i, Versions.Number(i)));
            sel.SelectedKey = selected != null && items.Contains(selected) ? selected : "";
        }
        var bin = _txtBin.Text.Trim();
        Fill(_selApache, Versions.List(bin, "apache", d => File.Exists(Path.Combine(d, "bin", "httpd.exe"))),
            string.IsNullOrEmpty(_selApache.SelectedKey) ? Result.ApacheVersion : _selApache.SelectedKey);
        Fill(_selMySql, Versions.List(bin, "mysql", d => File.Exists(Path.Combine(d, "bin", "mysqld.exe"))),
            string.IsNullOrEmpty(_selMySql.SelectedKey) ? Result.MySqlVersion : _selMySql.SelectedKey);
        Fill(_selMariaDb, Versions.List(bin, "mariadb", d => File.Exists(Path.Combine(d, "bin", "mariadbd.exe")) || File.Exists(Path.Combine(d, "bin", "mysqld.exe"))),
            string.IsNullOrEmpty(_selMariaDb.SelectedKey) ? Result.MariaDbVersion : _selMariaDb.SelectedKey);
        Fill(_selPostgres, Versions.List(bin, "postgresql", d => File.Exists(Path.Combine(d, "bin", "postgres.exe"))),
            string.IsNullOrEmpty(_selPostgres.SelectedKey) ? Result.PostgresVersion : _selPostgres.SelectedKey);
        Fill(_selMongo, Versions.List(bin, "mongodb", d => File.Exists(Path.Combine(d, "bin", "mongod.exe"))),
            string.IsNullOrEmpty(_selMongo.SelectedKey) ? Result.MongoVersion : _selMongo.SelectedKey);
    }

    private void LoadValues()
    {
        var c = Result;
        _swWindows.Checked = c.StartWithWindows;
        _swMinimized.Checked = c.StartMinimized;
        _swStartAll.Checked = c.StartAllOnLaunch;
        _swHotkey.Checked = c.TerminalHotkey;
        _swUpdates.Checked = c.CheckUpdates;
        _swWatch.Checked = c.WatchServices;
        _swBackup.Checked = c.MySqlBackupEnabled;
        _numBackupHours.Text = c.MySqlBackupHours.ToString();
        _numBackupKeep.Text = c.MySqlBackupKeep.ToString();
        _swTray.Checked = c.CloseToTray;
        _txtWww.Text = c.WwwRoot;
        _txtData.Text = c.MySqlDataDir;
        _txtBin.Text = c.BinRoot;
        _txtSuffix.Text = c.EffectiveHostPattern.Replace("{name}", L.T("{nombre}"));
        _selTerminal.SelectedKey = Terminals.Any(t => t.Key == c.Terminal) ? c.Terminal : "auto";
        _selLanguage.SelectedKey = L.Languages.Any(l => l.Code == c.Language) ? c.Language : "auto";
        _selTheme.SelectedKey = c.Theme is "light" or "dark" ? c.Theme : "auto";
        _numApache.Text = c.ApachePort.ToString();
        _numSsl.Text = c.ApacheSslPort.ToString();
        _numMySql.Text = c.MySqlPort.ToString();
        _txtPw.Text = c.MySqlRootPassword;
        _numSmtp.Text = c.MailpitSmtpPort.ToString();
        _numWeb.Text = c.MailpitWebPort.ToString();
        _swApache.Checked = c.ApacheEnabled;
        _swMySql.Checked = c.MySqlEnabled;
        _swMailpit.Checked = c.MailpitEnabled;
        _swNginx.Checked = c.NginxEnabled;
        _swRedis.Checked = c.RedisEnabled;
        _swMemcached.Checked = c.MemcachedEnabled;
        _numNginx.Text = c.NginxPort.ToString();
        _numNginxSsl.Text = c.NginxSslPort.ToString();
        _numRedis.Text = c.RedisPort.ToString();
        _numMemcached.Text = c.MemcachedPort.ToString();
        _swMariaDb.Checked = c.MariaDbEnabled;
        _swPostgres.Checked = c.PostgresEnabled;
        _swMongo.Checked = c.MongoEnabled;
        _numMariaDb.Text = c.MariaDbPort.ToString();
        _numPostgres.Text = c.PostgresPort.ToString();
        _numMongo.Text = c.MongoPort.ToString();
        FillVersions();
    }

    private bool Fail(string message, int page)
    {
        _error.Text = "⚠  " + message;
        Select(page);
        return false;
    }

    /// <summary>Avisos sobre terminaciones problemáticas. Devuelve false si el usuario prefiere corregirlo.</summary>
    private bool ConfirmDomain(string sample)
    {
        var tld = sample[(sample.LastIndexOf('.') + 1)..];
        // Terminaciones con HSTS obligatorio: el navegador fuerza https (sin el candado SSL el sitio no abre).
        string[] hsts = ["dev", "app", "page", "new", "day", "foo", "ing", "meme", "zip", "mov", "boo", "dad", "phd", "prof", "esq", "nexus", "bank", "insurance"];
        string? warning = null;
        if (hsts.Contains(tld) && !Result.SslEnabled)
            warning = L.T($"Los navegadores obligan a usar https en los dominios .{tld}: sin el candado SSL activado, tus sitios no abrirán.");
        else if (tld == "local")
            warning = L.T("Windows usa .local para buscar equipos en la red: tus sitios pueden tardar unos segundos en abrir. Se recomienda .test.");
        else if (tld == "localhost")
            warning = L.T("Algunos navegadores resuelven .localhost por su cuenta y no usan el archivo hosts. Se recomienda .test.");
        return warning == null || MessageBox.Show(this, warning + "\n\n" + L.T("¿Usarlo de todas formas?"), L.T("Preferencias"),
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
    }

    private bool Commit()
    {
        _error.Text = "";
        string bin = _txtBin.Text.Trim(), www = _txtWww.Text.Trim(), data = _txtData.Text.Trim();
        // Patrón del dominio: se acepta {nombre} o {name}; una terminación sola (".test" o "test") equivale a {name}.test.
        var pattern = _txtSuffix.Text.Trim().ToLowerInvariant().Replace("{nombre}", "{name}");
        if (!pattern.Contains("{name}")) pattern = "{name}" + (pattern.StartsWith('.') ? pattern : "." + pattern);
        var sample = pattern.Replace("{name}", "miapp");

        if (!Directory.Exists(www)) return Fail(L.T("La carpeta de proyectos (www) no existe."), 0);
        if (string.IsNullOrWhiteSpace(data)) return Fail(L.T("Indica la carpeta de datos de MySQL."), 0);
        if (!Directory.Exists(bin)) return Fail(L.T("La carpeta de programas (bin) no existe."), 0);
        if (pattern.Split("{name}").Length != 2 ||
            !System.Text.RegularExpressions.Regex.IsMatch(sample, @"^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$"))
            return Fail(L.T("El dominio debe ser como {nombre}.test (solo letras, números, guiones y puntos)."), 0);
        if (!ConfirmDomain(sample)) return false;

        var ports = new[] { _numApache, _numSsl, _numMySql, _numSmtp, _numWeb, _numNginx, _numNginxSsl, _numRedis, _numMemcached,
                            _numMariaDb, _numPostgres, _numMongo }
            .Select(i => i.IntValue).ToArray();
        if (ports.Any(p => p < 1 || p > 65535)) return Fail(L.T("Los puertos deben estar entre 1 y 65535."), 1);
        if (ports.Distinct().Count() != ports.Length) return Fail(L.T("Hay puertos repetidos."), 1);
        if (_numBackupHours.IntValue is < 1 or > 168) return Fail(L.T("Las copias deben hacerse cada 1 a 168 horas."), 1);
        if (_numBackupKeep.IntValue is < 1 or > 100) return Fail(L.T("Guarda entre 1 y 100 copias."), 1);

        if (!Directory.Exists(data) && MessageBox.Show(this,
                L.T("La carpeta de datos de MySQL no existe. Se creará una base de datos vacía al iniciar MySQL.\n¿Continuar?"),
                L.T("Preferencias"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return false;

        var c = Result;
        c.StartWithWindows = _swWindows.Checked;
        c.StartMinimized = _swMinimized.Checked;
        c.StartAllOnLaunch = _swStartAll.Checked;
        c.TerminalHotkey = _swHotkey.Checked;
        c.CheckUpdates = _swUpdates.Checked;
        c.WatchServices = _swWatch.Checked;
        c.MySqlBackupEnabled = _swBackup.Checked;
        c.MySqlBackupHours = _numBackupHours.IntValue;
        c.MySqlBackupKeep = _numBackupKeep.IntValue;
        c.CloseToTray = _swTray.Checked;
        c.WwwRoot = www;
        c.MySqlDataDir = data;
        c.BinRoot = bin;
        c.HostPattern = pattern;
        c.Terminal = _selTerminal.SelectedKey ?? "auto";
        c.Language = _selLanguage.SelectedKey ?? "auto";
        c.Theme = _selTheme.SelectedKey ?? "auto";
        c.ApachePort = ports[0];
        c.ApacheSslPort = ports[1];
        c.MySqlPort = ports[2];
        c.MailpitSmtpPort = ports[3];
        c.MailpitWebPort = ports[4];
        c.NginxPort = ports[5];
        c.NginxSslPort = ports[6];
        c.RedisPort = ports[7];
        c.MemcachedPort = ports[8];
        c.MariaDbPort = ports[9];
        c.PostgresPort = ports[10];
        c.MongoPort = ports[11];
        c.MariaDbEnabled = _swMariaDb.Checked;
        c.PostgresEnabled = _swPostgres.Checked;
        c.MongoEnabled = _swMongo.Checked;
        c.MariaDbVersion = string.IsNullOrEmpty(_selMariaDb.SelectedKey) ? null : _selMariaDb.SelectedKey;
        c.PostgresVersion = string.IsNullOrEmpty(_selPostgres.SelectedKey) ? null : _selPostgres.SelectedKey;
        c.MongoVersion = string.IsNullOrEmpty(_selMongo.SelectedKey) ? null : _selMongo.SelectedKey;
        c.ApacheEnabled = _swApache.Checked;
        c.MySqlEnabled = _swMySql.Checked;
        c.MailpitEnabled = _swMailpit.Checked;
        c.NginxEnabled = _swNginx.Checked;
        c.RedisEnabled = _swRedis.Checked;
        c.MemcachedEnabled = _swMemcached.Checked;
        c.MySqlRootPassword = _txtPw.Text;
        c.ApacheVersion = string.IsNullOrEmpty(_selApache.SelectedKey) ? null : _selApache.SelectedKey;
        c.MySqlVersion = string.IsNullOrEmpty(_selMySql.SelectedKey) ? null : _selMySql.SelectedKey;
        return true;
    }
}
