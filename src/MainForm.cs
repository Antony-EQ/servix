using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Servix;

public partial class MainForm : Form
{
    private readonly Config _cfg = Config.Load();
    private readonly ApacheService _apache;
    private readonly MySqlService _mysql;
    private readonly MailpitService _mailpit;
    private readonly NginxService _nginx;
    private readonly RedisService _redis;
    private readonly MariaDbService _mariadb;
    private readonly PostgresService _postgres;
    private readonly MongoService _mongo;
    private readonly MemcachedService _memcached;
    private readonly List<Service> _services;
    private TableLayoutPanel _root = null!;
    private readonly Panel _cardsHost = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private const int CardRowH = 148;

    /// <summary>Servicios habilitados en Preferencias (los únicos que se muestran e inician).</summary>
    private List<Service> Active => _services.Where(s => s.Enabled).ToList();

    private readonly Dictionary<Service, ServiceCard> _cards = [];
    private readonly ModernButton _phpPicker = new("", "") { Trailing = Theme.GChevron, FixedWidth = 200 };
    private readonly ListBox _sites = new()
    {
        Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None,
        DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 40, BackColor = Theme.Card,
    };
    private readonly TextBox _log = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.None, BackColor = Theme.LogBg, ForeColor = Theme.LogText, Font = Theme.Mono,
    };
    // Ancho fijo con "...": una ruta de www larga empujaba el menú y el registro fuera de la ventana.
    private readonly Label _subtitle = new() { AutoSize = false, AutoEllipsis = true, ForeColor = Theme.Muted, Font = Theme.Body };
    private readonly ToolTip _subtitleTip = new();
    private readonly StatusPill _pill = new();
    private readonly ModernButton _btnAll = new(L.T("Iniciar todo"), Theme.GPlay, primary: true);
    private readonly List<Control> _actionControls = [];
    private readonly NotifyIcon _tray = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };
    private readonly System.Windows.Forms.Timer _backupTimer = new() { Interval = 60_000 };
    private int _hoverSite = -1;
    private bool _busy, _exiting, _trayHintShown, _initialized, _startHidden;

    public MainForm(bool startHidden = false)
    {
        _startHidden = startHidden || _cfg.StartMinimized;
        _apache = new ApacheService(_cfg);
        _mysql = new MySqlService(_cfg);
        _mailpit = new MailpitService(_cfg);
        _nginx = new NginxService(_cfg);
        _redis = new RedisService(_cfg);
        _mariadb = new MariaDbService(_cfg);
        _postgres = new PostgresService(_cfg);
        _mongo = new MongoService(_cfg);
        _memcached = new MemcachedService(_cfg);
        _services = [_apache, _mysql, _mailpit, _nginx, _redis, _memcached, _mariadb, _postgres, _mongo];

        Text = L.T("Servix");
        Icon = Theme.AppIcon();
        Size = new Size(1040, 720);
        MinimumSize = new Size(900, 620);
        StartPosition = FormStartPosition.CenterScreen;
        Font = Theme.Body;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        DoubleBuffered = true;

        BuildUi();
        BuildTray();

        _timer.Tick += (_, _) => RefreshStatus();
        Load += OnLoad;
        FormClosing += OnFormClosing;
    }

    // ───────────────────────────── Barra de título del color del fondo (Windows 11) ─────────────────────────────
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? appName, string? idList);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int caption = Theme.Bg.R | Theme.Bg.G << 8 | Theme.Bg.B << 16;   // DWMWA_CAPTION_COLOR
            DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));
            int border = Theme.Border.R | Theme.Border.G << 8 | Theme.Border.B << 16; // DWMWA_BORDER_COLOR
            DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));
        }
        catch { /* Windows 10: se mantiene la barra estándar */ }
    }

    // ───────────────────────────── UI ─────────────────────────────
    private static Label SectionTitle(string text, Color? color = null) => new()
    {
        Text = text, AutoSize = true, Font = Theme.Semibold, ForeColor = color ?? Theme.Text,
        Margin = new Padding(0, 0, 0, 8),
    };

    private void BuildUi()
    {
        var root = _root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(24, 16, 24, 20), BackColor = Theme.Bg,
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));            // encabezado
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, CardRowH));  // servicios (1 fila cada 3)
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));        // PHP
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));        // sitios + registro
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));            // acciones

        root.Controls.Add(BuildHeader(), 0, 0);
        root.Controls.Add(_cardsHost, 0, 1);
        root.Controls.Add(BuildPhpCard(), 0, 2);
        root.Controls.Add(BuildMiddle(), 0, 3);
        root.Controls.Add(BuildActions(), 0, 4);
        Controls.Add(root);
        RebuildCards();
    }

    /// <summary>Vuelve a armar las tarjetas según los servicios habilitados (3 por fila).</summary>
    private void RebuildCards()
    {
        var old = _cardsHost.Controls.Cast<Control>().ToList();
        _cardsHost.Controls.Clear();
        foreach (var c in old) c.Dispose();
        _cards.Clear();

        int rows = Math.Max(1, (int)Math.Ceiling(Active.Count / 3.0));
        int extra = (rows - 1) * CardRowH;
        _root.RowStyles[1].Height = rows * CardRowH;
        MinimumSize = new Size(900, 620 + extra);
        if (Height < 720 + extra) Height = 720 + extra;

        _cardsHost.Controls.Add(BuildServiceCards());
    }

    private Control BuildHeader()
    {
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = true, Margin = new Padding(0, 0, 0, 16),
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 60));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var logo = new PictureBox { Image = Theme.Logo(46), Size = new Size(46, 46), Margin = new Padding(0, 2, 0, 0) };

        var titles = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0),
        };
        var titleRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        titleRow.Controls.Add(new Label
        {
            Text = "Servix", AutoSize = true, Font = Theme.Title, ForeColor = Theme.Text, Margin = new Padding(0),
        });
        titleRow.Controls.Add(new VersionBadge("v" + L.Version) { Margin = new Padding(6, 9, 0, 0) });
        titles.Controls.Add(titleRow);
        _subtitle.Margin = new Padding(2, 0, 0, 0);
        _subtitle.Height = TextRenderer.MeasureText("Ag", _subtitle.Font).Height + 2;
        titles.Controls.Add(_subtitle);

        var right = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0, 6, 0, 0) };
        var prefs = new ModernButton(L.T("Preferencias"), Theme.GSettings) { Margin = new Padding(0) };
        prefs.Click += async (_, _) => await OpenPreferences();
        _actionControls.Add(prefs);
        var menuBtn = new ModernButton(L.T("Menú"), Theme.GMenu) { Margin = new Padding(0, 0, 8, 0) };
        var mainMenu = NewMenu();
        mainMenu.Closed += (_, _) => menuBtn.Active = false;
        menuBtn.Click += (_, _) =>
        {
            FillMainMenu(mainMenu);
            menuBtn.Active = true;
            mainMenu.Show(menuBtn, new Point(0, menuBtn.Height + 4));
        };
        right.Controls.AddRange([_pill, menuBtn, prefs]);
        _headerRight = right;

        header.Controls.Add(logo, 0, 0);
        header.Controls.Add(titles, 1, 0);
        header.Controls.Add(right, 2, 0);
        // El subtítulo ocupa lo que dejan el logo y los botones de la derecha.
        void FitSubtitle() =>
            _subtitle.Width = Math.Max(120, header.ClientSize.Width - 60 - right.Width - right.Margin.Horizontal - 16);
        header.SizeChanged += (_, _) => FitSubtitle();
        right.SizeChanged += (_, _) => FitSubtitle();
        return header;
    }

    private Control BuildServiceCards()
    {
        var all = new (Service S, string Initial, Color Accent)[]
        {
            (_apache, "A", Color.FromArgb(234, 88, 12)),
            (_mysql, "M", Color.FromArgb(2, 132, 199)),
            (_mailpit, "@", Color.FromArgb(124, 58, 237)),
            (_nginx, "N", Color.FromArgb(22, 163, 74)),
            (_redis, "R", Color.FromArgb(220, 38, 38)),
            (_memcached, "Mc", Color.FromArgb(13, 148, 136)),
            (_mariadb, "Ma", Color.FromArgb(146, 64, 14)),
            (_postgres, "Pg", Color.FromArgb(37, 99, 235)),
            (_mongo, "Mo", Color.FromArgb(21, 128, 61)),
        };
        var meta = all.Where(m => m.S.Enabled).ToArray();
        int rows = Math.Max(1, (int)Math.Ceiling(meta.Length / 3.0));

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = rows, Margin = Padding.Empty };
        for (int i = 0; i < 3; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        for (int r = 0; r < rows; r++) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, CardRowH));

        for (int i = 0; i < meta.Length; i++)
        {
            var (s, initial, accent) = meta[i];
            int col = i % 3;
            var card = new ServiceCard(s.Name, initial, accent)
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(col == 0 ? 0 : 6, 0, col == 2 ? 0 : 6, 12),
                Version = Versions.Number(s.Version),
                PortText = s.PortText,
            };
            card.ToggleClicked += async (_, _) =>
                await RunBusy(() => s.IsRunning ? s.StopAsync(Log) : s.StartAsync(Log), s);
            if (s == _nginx)
            {
                card.Actions.Add(new CardAction
                {
                    Glyph = () => _cfg.SslEnabled ? Theme.GLock : Theme.GUnlock,
                    Tip = () => _cfg.SslEnabled ? L.T("SSL activado (clic para desactivar)") : L.T("Activar SSL (https)"),
                    Active = () => _cfg.SslEnabled,
                    OnClick = async () => await ToggleSsl(),
                });
                card.Actions.Add(new CardAction
                {
                    Glyph = () => Theme.GReload,
                    Tip = () => L.T("Recargar Nginx (aplica sitios, configuración y versión de PHP)"),
                    OnClick = async () => await RunBusy(async () =>
                    {
                        if (_nginx.IsRunning) await _nginx.RestartAsync(Log);
                        else Log(L.T("Nginx no está en ejecución; los cambios se aplicarán al iniciarlo."));
                    }, _nginx),
                });
            }
            if (s == _apache)
            {
                card.Actions.Add(new CardAction
                {
                    Glyph = () => _cfg.SslEnabled ? Theme.GLock : Theme.GUnlock,
                    Tip = () => _cfg.SslEnabled ? L.T("SSL activado (clic para desactivar)") : L.T("Activar SSL (https)"),
                    Active = () => _cfg.SslEnabled,
                    OnClick = async () => await ToggleSsl(),
                });
                card.Actions.Add(new CardAction
                {
                    Glyph = () => Theme.GReload,
                    Tip = () => L.T("Recargar Apache (aplica sitios y configuración)"),
                    OnClick = async () => await RunBusy(async () =>
                    {
                        if (_apache.IsRunning) await _apache.RestartAsync(Log);
                        else Log(L.T("Apache no está en ejecución; los cambios se aplicarán al iniciarlo."));
                    }, _apache),
                });
            }
            _cards[s] = card;
            grid.Controls.Add(card, col, i / 3);
        }
        return grid;
    }

    private Control BuildPhpCard()
    {
        var card = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(18, 16, 18, 12), Margin = new Padding(0, 0, 0, 12) };
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        row.Controls.Add(new Label
        {
            Text = L.T("PHP"), AutoSize = true, Font = Theme.Semibold, ForeColor = Theme.Text, Margin = new Padding(0, 10, 14, 0),
        });
        _phpPicker.Margin = new Padding(0, 0, 8, 0);
        _phpPicker.Click += (_, _) =>
        {
            _phpPicker.Active = true;
            PopupList.Show(_phpPicker, PhpEntries(), () => _phpPicker.Active = false);
        };
        UpdatePhpPicker();

        var ini = new ModernButton("php.ini", Theme.GEdit) { Margin = new Padding(0, 0, 14, 0) };
        ini.Click += (_, _) =>
        {
            if (_apache.PhpDir is string dir && File.Exists(Path.Combine(dir, "php.ini")))
                Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Path.Combine(dir, "php.ini")}\"") { UseShellExecute = true });
            else Log(L.T("Esta versión de PHP aún no tiene php.ini (se crea al iniciar Apache)."));
        };

        _actionControls.Add(_phpPicker);
        row.Controls.AddRange([_phpPicker, ini]);
        row.Controls.Add(new Label
        {
            Text = L.T("Al cambiar de versión, Apache se reinicia solo."), AutoSize = true,
            ForeColor = Theme.Muted, Margin = new Padding(0, 11, 0, 0),
        });
        card.Controls.Add(row);
        return card;
    }

    private Control BuildMiddle()
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0, 0, 0, 16) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));

        // Sitios
        var sitesCard = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 6, 0) };
        var sitesLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
        sitesLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sitesLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        sitesLayout.Controls.Add(SectionTitle(L.T("Sitios")), 0, 0);
        sitesLayout.Controls.Add(_sites, 0, 1);
        sitesCard.Controls.Add(sitesLayout);

        _sites.DrawItem += DrawSite;
        _sites.MouseMove += (_, e) =>
        {
            int i = _sites.IndexFromPoint(e.Location);
            if (i != _hoverSite) { _hoverSite = i; _sites.Cursor = i >= 0 ? Cursors.Hand : Cursors.Default; _sites.Invalidate(); }
        };
        _sites.MouseLeave += (_, _) => { _hoverSite = -1; _sites.Invalidate(); };
        _sites.MouseClick += (_, e) =>
        {
            int i = _sites.IndexFromPoint(e.Location);
            if (e.Button == MouseButtons.Left && i >= 0 && _sites.Items[i] is string url) Proc.Open(url);
        };
        _sites.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right) ShowSiteMenu(_sites.IndexFromPoint(e.Location), e.Location);
        };

        // Registro (consola oscura)
        var logCard = new CardPanel
        {
            Dock = DockStyle.Fill, Margin = new Padding(6, 0, 0, 0), BackColor = Theme.LogBg, BorderColor = Theme.LogBg,
        };
        var logLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
        logLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        logLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        // Título y, a la derecha, el acceso al visor completo de registros.
        var logHeader = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
        logHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        logHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        logHeader.Controls.Add(SectionTitle(L.T("Registro"), Color.FromArgb(226, 232, 240)), 0, 0);
        var viewLogs = new Label
        {
            Text = L.T("Ver todos los registros") + " →", AutoSize = true, Font = Theme.Small,
            ForeColor = Color.FromArgb(148, 163, 184), Cursor = Cursors.Hand, Margin = new Padding(0, 3, 4, 8),
            UseMnemonic = false,
        };
        viewLogs.MouseEnter += (_, _) => viewLogs.ForeColor = Color.FromArgb(226, 232, 240);
        viewLogs.MouseLeave += (_, _) => viewLogs.ForeColor = Color.FromArgb(148, 163, 184);
        viewLogs.Click += (_, _) => OpenLogs();
        logHeader.Controls.Add(viewLogs, 1, 0);
        logLayout.Controls.Add(logHeader, 0, 0);
        logLayout.Controls.Add(_log, 0, 1);
        _log.HandleCreated += (_, _) => { try { SetWindowTheme(_log.Handle, "DarkMode_Explorer", null); } catch { } };
        logCard.Controls.Add(logLayout);

        grid.Controls.Add(sitesCard, 0, 0);
        grid.Controls.Add(logCard, 1, 0);
        return grid;
    }

    private void DrawSite(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(Theme.Card)) g.FillRectangle(bg, e.Bounds);

        var r = new RectangleF(e.Bounds.X, e.Bounds.Y + 2, e.Bounds.Width - 2, e.Bounds.Height - 4);
        if (e.Index == _hoverSite)
        {
            using var path = Theme.Round(r, 8);
            using var b = new SolidBrush(Theme.Subtle);
            g.FillPath(b, path);
        }

        var url = (string)_sites.Items[e.Index];
        var host = url.Replace("https://", "").Replace("http://", "");
        if (url.StartsWith("https://"))
            Theme.Draw(g, Theme.GLock, Theme.IconsSmall, Theme.Success,
                new Rectangle(e.Bounds.X + 40 + TextRenderer.MeasureText(host, Theme.Body).Width + 6, e.Bounds.Y, 16, e.Bounds.Height));
        var b0 = e.Bounds;
        Theme.Draw(g, Theme.GGlobe, Theme.Icons, Theme.Primary, new Rectangle(b0.X + 10, b0.Y, 24, b0.Height));
        Theme.Draw(g, host, Theme.Body, Theme.Text, new Rectangle(b0.X + 40, b0.Y, b0.Width - 110, b0.Height));
        if (e.Index == _hoverSite)
            Theme.Draw(g, L.T("Abrir  ") + Theme.GOpen, Theme.Small, Theme.Primary,
                new Rectangle(b0.Right - 80, b0.Y, 68, b0.Height), TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        else if (SiteBadge(e.Index) is string badge)
            Theme.Draw(g, badge, Theme.Small, Theme.Muted,
                new Rectangle(b0.Right - 110, b0.Y, 98, b0.Height), TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
    }

    private Control BuildActions()
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0) };

        _btnAll.Click += async (_, _) => await ToggleAll();
        _btnAll.Margin = new Padding(0, 0, 16, 0);

        var web = new ModernButton(L.T("Web"), Theme.GGlobe);
        web.Click += (_, _) => Proc.Open($"http://localhost{(_cfg.ApachePort == 80 ? "" : ":" + _cfg.ApachePort)}");
        var db = new ModernButton(L.T("Base de datos"), Theme.GDatabase);
        db.Click += (_, _) => OpenDatabase();
        var mail = new ModernButton(L.T("Correo"), Theme.GMail);
        mail.Click += async (_, _) => await OpenMail();
        var term = new ModernButton(L.T("Terminal"), Theme.GTerminal);
        term.Click += (_, _) => OpenTerminal();
        var www = new ModernButton("www", Theme.GFolder);
        www.Click += (_, _) => Proc.Open(_cfg.WwwRoot);
        var reload = new ModernButton(L.T("Recargar sitios"), Theme.GRefresh);
        reload.Click += async (_, _) => await RunBusy(async () =>
        {
            HostsFile.ForgetDeclined();
            if (_apache.IsRunning) await _apache.RestartAsync(Log);
            else Log(L.T("Sitios recargados (se aplicarán al iniciar Apache)."));
        }, _apache);

        _actionControls.AddRange([_btnAll, reload]);
        bar.Controls.AddRange([_btnAll, web, db, mail, term, www, reload]);
        return bar;
    }

    private void BuildTray()
    {
        _tray.Icon = Theme.AppIcon(SystemInformation.SmallIconSize.Width);
        _tray.Text = L.T("Servix");
        _tray.Visible = true;
        // El menú se arma cada vez que se abre, para reflejar estados y versiones actuales.
        var menu = NewMenu();
        menu.Opening += (_, _) => FillMainMenu(menu);
        menu.Items.Add("…"); // evita que el primer clic se ignore por estar vacío
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowWindow();
    }

    private void ShowWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    /// <summary>Permite arrancar oculto (solo icono junto al reloj) sin que la ventana parpadee.</summary>
    protected override void SetVisibleCore(bool value)
    {
        if (_startHidden && !IsHandleCreated)
        {
            _startHidden = false;
            CreateHandle();
            BeginInvoke(() => OnLoad(this, EventArgs.Empty));
            value = false;
        }
        base.SetVisibleCore(value);
    }

    private static string PhpLabel(string folder) =>
        L.T($"PHP {Versions.Number(folder)}") + (folder.Contains("nts", StringComparison.OrdinalIgnoreCase) ? " NTS" : "");

    private void UpdatePhpPicker()
    {
        var current = _apache.PhpDir == null ? null : Path.GetFileName(_apache.PhpDir);
        _phpPicker.SetContent(current == null ? L.T("Sin PHP") : PhpLabel(current), Theme.GTerminal);
    }

    private IEnumerable<PopupList.Entry> PhpEntries()
    {
        var current = _apache.PhpDir == null ? null : Path.GetFileName(_apache.PhpDir);
        foreach (var v in Versions.List(_cfg.BinRoot, "php", Versions.IsApachePhp))
        {
            var hasIni = File.Exists(Path.Combine(_cfg.BinRoot, "php", v, "php.ini"));
            yield return new PopupList.Entry(PhpLabel(v), hasIni ? "" : L.T("sin php.ini"), v == current,
                async () => await ChangePhp(v));
        }
    }

    private bool _sslTrustAsked;

    /// <summary>
    /// Instala la CA de Servix como confiable. Se ejecuta en el hilo de la ventana para que
    /// la confirmación de Windows aparezca al frente (desde segundo plano quedaba oculta y bloqueaba todo).
    /// </summary>
    private void PrepareSslTrust()
    {
        if (!_cfg.SslEnabled || _sslTrustAsked) return;
        try
        {
            if (Ssl.IsTrusted()) return;
            _sslTrustAsked = true; // si lo rechazas, no se vuelve a preguntar en esta sesión
            Log(L.T("SSL: Windows te pedirá confirmar el certificado de Servix. Pulsa \"Sí\" para que el navegador confíe en tus sitios."));
            Activate();
            Ssl.EnsureCa(trust: true, Log);
        }
        catch (Exception ex) { Log(L.T("SSL: ") + ex.Message); }
    }

    /// <summary>Abre la bandeja de Mailpit; si está apagado, lo enciende primero.</summary>
    private async Task OpenMail()
    {
        if (!_mailpit.IsRunning)
        {
            if (_busy) { Log(L.T("Espera a que termine la operación en curso.")); return; }
            Log(L.T("Mailpit estaba apagado; encendiéndolo..."));
            await RunBusy(() => _mailpit.StartAsync(Log), _mailpit);
        }
        if (_mailpit.IsRunning) Proc.Open(_mailpit.WebUrl);
        else Log(L.T("No se pudo abrir el correo: Mailpit no arrancó."));
    }

    private async Task ToggleSsl()
    {
        _cfg.SslEnabled = !_cfg.SslEnabled;
        _cfg.Save();
        Log(_cfg.SslEnabled ? L.T("SSL activado: tus sitios también responderán por https://") : L.T("SSL desactivado."));
        RefreshStatus();
        RefreshSites();
        if (_apache.IsRunning || _nginx.IsRunning)
            await RunBusy(async () =>
            {
                if (_apache.IsRunning) await _apache.RestartAsync(Log);
                if (_nginx.IsRunning) await _nginx.RestartAsync(Log);
            });
        else if (_cfg.SslEnabled) Log(L.T("Se generarán los certificados al iniciar el servidor web."));
    }

    // ───────────────────────────── Preferencias ─────────────────────────────
    private async Task OpenPreferences()
    {
        if (_busy) return;
        using var dlg = new PreferencesForm(_cfg);
        var answer = dlg.ShowDialog(this);
        if (dlg.ImportRequested) { await ImportFromLaragon(); return; }
        if (answer != DialogResult.OK) return;
        var next = dlg.Result;

        // Si cambia algo que afecta a los servicios en marcha, se detienen con la config vieja
        // y se vuelven a iniciar con la nueva.
        // (Cualquier ajuste salvo los de arranque/ventana/terminal afecta a los servicios.)
        string[] uiOnly = [nameof(Config.StartWithWindows), nameof(Config.StartMinimized), nameof(Config.StartAllOnLaunch),
                           nameof(Config.CloseToTray), nameof(Config.Terminal), nameof(Config.MySqlRootPassword),
                           nameof(Config.Language), nameof(Config.MySqlBackupEnabled), nameof(Config.MySqlBackupHours),
                           nameof(Config.MySqlBackupKeep), nameof(Config.ShareProvider),
                           nameof(Config.WindowsPath), nameof(Config.TerminalHotkey), nameof(Config.Theme),
                           nameof(Config.CheckUpdates), nameof(Config.SkippedVersion), nameof(Config.WatchServices),
                           nameof(Config.Tasks)];
        bool languageChanged = next.Language != _cfg.Language || next.Theme != _cfg.Theme;
        bool affectsServices = typeof(Config).GetProperties()
            .Where(p => p.CanRead && p.CanWrite && !uiOnly.Contains(p.Name))
            // Se compara el contenido (las listas, como SitePhp, son objetos distintos en cada copia).
            .Any(p => System.Text.Json.JsonSerializer.Serialize(p.GetValue(next)) != System.Text.Json.JsonSerializer.Serialize(p.GetValue(_cfg)));
        var enabledBefore = string.Join(",", _services.Select(s => s.Enabled));
        var wasRunning = affectsServices ? _services.Where(s => s.IsRunning).ToList() : [];

        await RunBusy(async () =>
        {
            foreach (var s in wasRunning.AsEnumerable().Reverse()) await s.StopAsync(Log);

            _cfg.CopyFrom(next);
            _cfg.Save();
            try
            {
                AutoStart.Apply(_cfg.StartWithWindows);
            }
            catch (Exception ex)
            {
                Log(L.T("No se pudo configurar el inicio con Windows: ") + ex.Message);
            }
            BeginInvoke(() => ApplyHotkey());
            Log(L.T("Preferencias guardadas.") + (_cfg.StartWithWindows ? L.T(" Servix iniciará con Windows.") : ""));

            if (languageChanged)
            {
                Log(L.T("Apariencia cambiada. Servix se reiniciará para aplicarla."));
                BeginInvoke(RestartForLanguage);
                return;
            }

            bool enabledChanged = enabledBefore != string.Join(",", _services.Select(s => s.Enabled));
            BeginInvoke(() =>
            {
                if (enabledChanged) RebuildCards();
                foreach (var (s, card) in _cards)
                {
                    card.Version = Versions.Number(s.Version);
                    card.PortText = s.PortText;
                }
                UpdatePhpPicker();
            });

            // Los que se deshabilitaron se apagan; el resto vuelve a encenderse.
            foreach (var s in _services.Where(s => !s.Enabled && s.IsRunning)) await s.StopAsync(Log);
            foreach (var s in wasRunning.Where(s => s.Enabled)) await s.StartAsync(Log);
        });
    }

    // ───────────────────────────── Importar desde Laragon ─────────────────────────────
    private async Task ImportFromLaragon()
    {
        var src = LaragonImporter.DefaultSource;
        if (Process.GetProcessesByName("laragon").Length > 0)
        {
            MessageBox.Show(this, L.T("Cierra Laragon antes de importar (clic derecho en su icono → Salir).\n") +
                L.T("Su MySQL no puede estar usando la base de datos mientras se copia."),
                L.T("Importar desde Laragon"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (MessageBox.Show(this,
                L.T($"Se copiarán a {Paths.Root}:\n\n") +
                L.T("  • Programas: Apache, PHP, MySQL, Mailpit, Cmder, HeidiSQL, Git, Node... (~1.5 GB)\n") +
                L.T("  • Proyectos de www (los enlaces se recrean apuntando a la misma carpeta)\n") +
                L.T("  • Bases de datos\n") +
                L.T("  • Tus vhosts propios y php.ini (con las rutas corregidas)\n\n") +
                L.T("Los servicios se detendrán mientras se copia y se volverán a iniciar al terminar.\n") +
                L.T($"{src} no se modifica.\n\n¿Continuar?"),
                L.T("Importar desde Laragon"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        var wasRunning = _services.Where(s => s.IsRunning).ToList();
        await RunBusy(async () =>
        {
            foreach (var s in wasRunning.AsEnumerable().Reverse()) await s.StopAsync(Log);
            if (_services.Any(s => s.IsRunning))
            {
                Log(L.T("No se puede importar: hay servicios de otro programa usando los puertos."));
                return;
            }
            LaragonImporter.Run(src, _cfg, Log);
            BeginInvoke(() =>
            {
                foreach (var (s, card) in _cards)
                {
                    card.Version = Versions.Number(s.Version);
                    card.PortText = s.PortText;
                }
                UpdatePhpPicker();
            });
            foreach (var s in wasRunning) await s.StartAsync(Log);
        });
    }

    // ───────────────────────────── Lógica ─────────────────────────────
    private async void OnLoad(object? sender, EventArgs e)
    {
        if (_initialized) return;
        _initialized = true;

        try { AutoStart.Apply(_cfg.StartWithWindows); } catch { /* sin acceso al registro */ }
        Cli.EnsureShim();
        CmderSetup.Ensure(_cfg, Log);
        StartCommandServer();
        EnableDrop(this);
        if (Program.FirstRun) BeginInvoke(() => OpenQuickAdd(QuickAdd.Essentials));
        ApplyHotkey();

        Log($"Servix {L.Version}");
        Log($"bin: {_cfg.BinRoot}");
        Log($"www: {_cfg.WwwRoot}");
        Log(L.T($"datos MySQL: {_cfg.MySqlDataDir}"));
        if (_cfg.UsesExternalPaths(out var external))
            Log(L.T($"Servix todavía usa archivos de {external}. Para tener todo en {Paths.Root}, ") +
                L.T("ve a Preferencias → General → Importar desde Laragon."));
        if (Process.GetProcessesByName("laragon").Length > 0)
            Log(L.T("Aviso: Laragon está abierto. Detén sus servicios o ciérralo para liberar los puertos 80/3306."));

        RefreshSites();
        RefreshStatus();
        _timer.Start();
        Scheduler.Start(_cfg);
        _backupTimer.Tick += (_, _) => { CheckBackup(); MaybeCheckUpdates(); RunTasks(); };
        _backupTimer.Start();

        InitUpdates();
        InitWatch();
        if (_cfg.StartAllOnLaunch) await RunBusy(StartAll);
        StartAutoRunProcs();
    }

    private async void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_exiting || e.CloseReason != CloseReason.UserClosing) return;
        if (_cfg.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            if (!_trayHintShown)
            {
                _balloonAction = null;
                _tray.ShowBalloonTip(3000, L.T("Servix"), L.T("Sigue funcionando aquí. Clic derecho → Salir para cerrarlo."), ToolTipIcon.Info);
                _trayHintShown = true;
            }
            return;
        }
        e.Cancel = true;
        await ExitApp();
    }

    /// <summary>Cierra la ventana y abre una instancia nueva; los servicios siguen funcionando.</summary>
    private void RestartForLanguage()
    {
        CloseKeepingServices();
        System.Diagnostics.Process.Start(Environment.ProcessPath!, "--restart");
    }

    /// <summary>Cierra Servix sin apagar los servicios (para reiniciarlo o actualizarlo).</summary>
    private void CloseKeepingServices()
    {
        Share.StopAll();
        Procfile.StopAll();
        _exiting = true;
        _timer.Stop();
        _tray.Visible = false;
        _tray.Dispose();
        Application.Exit();
    }

    private async Task ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        _timer.Stop();
        Share.StopAll();
        Procfile.StopAll();
        if (_services.Any(s => s.IsRunning))
        {
            Log(L.T("Deteniendo servicios antes de salir..."));
            await Task.Run(StopAll);
        }
        _tray.Visible = false;
        _tray.Dispose();
        Application.Exit();
    }

    private Task StartAll() => ServiceGroup.StartAsync(Active, Log);

    private Task StopAll() => ServiceGroup.StopAsync(_services, Log);

    private Task ToggleAll() =>
        RunBusy(() => _services.Any(s => s.IsRunning) ? StopAll() : StartAll());

    private async Task ChangePhp(string v)
    {
        if (_busy || (_apache.PhpDir != null && Path.GetFileName(_apache.PhpDir) == v)) return;
        _cfg.PhpVersion = v;
        _cfg.Save();
        Log(L.T($"PHP cambiado a {Versions.Number(v)}."));
        UpdatePhpPicker();
        RefreshStatus();
        SyncWindowsPath();
        if (_apache.IsRunning || _nginx.IsRunning)
            await RunBusy(async () =>
            {
                if (_apache.IsRunning) await _apache.RestartAsync(Log);
                if (_nginx.IsRunning) await _nginx.RestartAsync(Log); // php-cgi con la nueva versión
            });
    }

    /// <summary>Ejecuta una operación en segundo plano; <paramref name="only"/> marca solo esa tarjeta como ocupada.</summary>
    private async Task RunBusy(Func<Task> op, Service? only = null)
    {
        if (_busy) return;
        PrepareSslTrust();
        _busy = true;
        foreach (var c in _actionControls) c.Enabled = false;
        foreach (var (s, card) in _cards) card.Busy = only == null || only == s;
        _pill.Set(L.T("Trabajando…"), Theme.Warn);
        try { await Task.Run(op); }
        catch (Exception ex) { Log(L.T("Error: ") + ex.Message); }
        finally
        {
            _busy = false;
            foreach (var c in _actionControls) c.Enabled = true;
            foreach (var card in _cards.Values) card.Busy = false;
            RefreshStatus();
            RefreshSites();
        }
    }

    private void RefreshStatus()
    {
        int running = 0;
        foreach (var (s, card) in _cards)
        {
            bool on = s.IsRunning;
            if (on) running++;
            card.Running = on;
            if (card.PortText != s.PortText) card.PortText = s.PortText;
        }

        if (running > 0) _btnAll.SetContent(L.T("Detener todo"), Theme.GStop);
        else _btnAll.SetContent(L.T("Iniciar todo"), Theme.GPlay);

        if (!_busy)
        {
            if (_cards.Count > 0 && running == _cards.Count) _pill.Set(L.T("Todo en ejecución"), Theme.Success);
            else if (running > 0) _pill.Set(L.T($"{running} de {_cards.Count} activos"), Theme.Primary);
            else _pill.Set(L.T("Detenido"), Theme.Muted);
        }

        var php = _apache.PhpDir == null ? L.T("sin PHP") : L.T("PHP ") + Versions.Number(Path.GetFileName(_apache.PhpDir));
        _subtitle.Text = $"{php}   ·   {_cfg.WwwRoot}";
        _subtitleTip.SetToolTip(_subtitle, _cfg.WwwRoot);
        Text = L.T("Servix");
        _tray.Text = $"Servix {L.Version}\n" + (running > 0 ? L.T($"{running} servicios activos") : L.T("Detenido"));
        WatchServices();
    }

    private void RefreshSites()
    {
        var url = _cfg.SslEnabled
            ? "https://{0}" + (_cfg.ApacheSslPort == 443 ? "" : ":" + _cfg.ApacheSslPort)
            : "http://{0}" + (_cfg.ApachePort == 80 ? "" : ":" + _cfg.ApachePort);
        _sites.BeginUpdate();
        _sites.Items.Clear();
        _siteList = VirtualHosts.Scan(_cfg);
        foreach (var s in _siteList) _sites.Items.Add(string.Format(url, s.Host));
        _sites.EndUpdate();
    }

    private void Log(string msg)
    {
        if (InvokeRequired) { BeginInvoke(() => Log(msg)); return; }
        _log.AppendText($"{DateTime.Now:HH:mm:ss}  {msg}\r\n");
    }

    private void OpenDatabase()
    {
        var heidi = Path.Combine(_cfg.BinRoot, "heidisql", "heidisql.exe");
        if (File.Exists(heidi)) Proc.Open(heidi);
        else Log(L.T("No se encontró HeidiSQL en bin\\heidisql. Usa tu cliente de MySQL con 127.0.0.1:") + _cfg.MySqlPort);
    }

    /// <summary>
    /// Abre la terminal elegida (Cmder, Windows Terminal o CMD) en www,
    /// con php, mysql, composer, node, git y python en el PATH.
    /// </summary>
    private void OpenTerminal(string? folder = null, string? phpDir = null)
    {
        var devPath = DevPath(phpDir);
        var fullPath = devPath + ";" + Environment.GetEnvironmentVariable("PATH");
        var dir = folder != null && Directory.Exists(folder) ? folder : Directory.Exists(_cfg.WwwRoot) ? _cfg.WwwRoot : Paths.Home;

        var cmder = Path.Combine(_cfg.BinRoot, "cmder", "Cmder.exe");
        var wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Microsoft\WindowsApps\wt.exe");
        var kind = _cfg.Terminal switch
        {
            "cmder" when File.Exists(cmder) => "cmder",
            "wt" when File.Exists(wt) => "wt",
            "cmd" => "cmd",
            _ => File.Exists(cmder) ? "cmder" : File.Exists(wt) ? "wt" : "cmd",
        };

        try
        {
            switch (kind)
            {
                case "cmder":
                {
                    // Cmder (ConEmu) hereda el entorno del proceso que lo abre.
                    var psi = new ProcessStartInfo(cmder, $"/START \"{dir}\"") { UseShellExecute = false };
                    psi.Environment["PATH"] = fullPath;
                    Process.Start(psi);
                    break;
                }
                case "wt":
                {
                    // Windows Terminal puede reutilizar una ventana ya abierta (con otro entorno),
                    // así que el PATH se pasa dentro del propio comando.
                    var psi = new ProcessStartInfo(wt,
                        $"-w new --title Servix -d \"{dir}\" cmd /k \"set \"PATH={devPath};%PATH%\" && php -v\"")
                    { UseShellExecute = false };
                    Process.Start(psi);
                    break;
                }
                default:
                {
                    var psi = new ProcessStartInfo("cmd.exe", "/K title Servix && php -v")
                    {
                        UseShellExecute = false, WorkingDirectory = dir,
                    };
                    psi.Environment["PATH"] = fullPath;
                    Process.Start(psi);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            Log(L.T($"No se pudo abrir la terminal ({kind}): {ex.Message}"));
        }
    }
}
