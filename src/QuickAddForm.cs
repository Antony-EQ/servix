namespace Servix;

/// <summary>Quick add: descarga e instala versiones de PHP, Apache, MySQL, Node.js, etc. con un clic.</summary>
public sealed class QuickAddForm : Form
{
    private const int CardW = 700;
    private const int InnerW = CardW - 40;

    private readonly Config _cfg;
    private readonly Action<string> _log;
    private readonly List<PackageRow> _rows = [];
    private readonly Label _status = new() { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 0, 0, 6) };
    private readonly ProgressLine _progress = new() { Height = 6, Dock = DockStyle.Top, Visible = false };
    private readonly ModernButton _cancel = new(L.T("Cancelar descarga"), "") { Visible = false };
    private CancellationTokenSource? _cts;

    /// <summary>Se instaló algo: la ventana principal debe refrescar versiones.</summary>
    public bool Changed { get; private set; }
    /// <summary>Se instaló un sitio en www (phpMyAdmin, Adminer): hay que recargar los sitios.</summary>
    public bool SitesChanged { get; private set; }

    private readonly string[] _auto;

    /// <param name="autoInstall">Ids de paquetes que se instalan solos al abrir (primer arranque).</param>
    public QuickAddForm(Config cfg, Action<string> log, string[]? autoInstall = null)
    {
        _auto = autoInstall ?? [];
        _cfg = cfg;
        _log = log;
        Text = "Quick add";
        Font = Theme.Body;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(CardW + 64, 680);
        Icon = Theme.AppIcon();
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape && _cts == null) Close(); };
        FormClosing += (_, e) =>
        {
            if (_cts == null) return;
            e.Cancel = true;
            _status.Text = L.T("Espera a que termine la instalación o cancela la descarga.");
        };
        BuildUi();
        Shown += async (_, _) => await LoadVersions();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WindowStyle.Apply(this);
    }

    private void BuildUi()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = Theme.Bg };
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));

        var page = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
            Padding = new Padding(30, 22, 20, 10),
        };
        page.Controls.Add(new Label
        {
            Text = "Quick add", AutoSize = true, Font = new Font("Segoe UI Semibold", 14f), ForeColor = Theme.Text,
            Margin = new Padding(0, 0, 0, 2),
        });
        page.Controls.Add(new Label
        {
            Text = L.T("Descarga e instala programas desde sus sitios oficiales. Cada versión queda en su propia carpeta dentro de bin."),
            AutoSize = true, MaximumSize = new Size(CardW, 0), ForeColor = Theme.Muted, Margin = new Padding(0, 0, 0, 16),
        });

        foreach (var group in QuickAdd.Catalog.GroupBy(p => p.Group))
        {
            var rows = group.Select(p => new PackageRow(this, p)).ToList();
            _rows.AddRange(rows);
            page.Controls.Add(Card(L.T(group.Key), rows.Select(r => r.Panel).ToArray()));
        }
        page.Controls.Add(new Panel { Size = new Size(CardW, 20), Margin = Padding.Empty });

        // Barra inferior: progreso, estado y botones.
        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(30, 0, 30, 12) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        bottom.Paint += (_, e) => { using var p = new Pen(Theme.Border); e.Graphics.DrawLine(p, 0, 0, bottom.Width, 0); };
        var progressHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 10, 0, 2), Margin = Padding.Empty };
        progressHost.Controls.Add(_progress);
        bottom.Controls.Add(progressHost, 0, 0);
        bottom.SetColumnSpan(progressHost, 2);
        _status.Anchor = AnchorStyles.Left;
        bottom.Controls.Add(_status, 0, 1);
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
        _cancel.Click += (_, _) => _cts?.Cancel();
        var close = new ModernButton(L.T("Cerrar"), "") { Margin = Padding.Empty };
        close.Click += (_, _) => Close();
        buttons.Controls.AddRange([_cancel, close]);
        bottom.Controls.Add(buttons, 1, 1);

        root.Controls.Add(page, 0, 0);
        root.Controls.Add(bottom, 0, 1);
        Controls.Add(root);
    }

    private static CardPanel Card(string title, Control[] rows)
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

    private async Task LoadVersions()
    {
        _status.Text = L.T("Buscando versiones disponibles...");
        await Task.WhenAll(_rows.Select(r => r.LoadAsync()));
        if (_cts == null) _status.Text = L.T("Elige una versión y pulsa Instalar.");
        foreach (var id in _auto)
        {
            var row = _rows.FirstOrDefault(r => r.Package.Id == id);
            if (row?.Recommended() is PkgVersion v && !row.Package.IsInstalled(_cfg, v)
                && !(row.Package.Replaces && row.Package.Installed(_cfg).Length > 0))
                await InstallAsync(row, v);
        }
        if (_auto.Length > 0) _status.Text = L.T("Listo: ya puedes encender los servicios con Iniciar todo.");
    }

    private async Task InstallAsync(PackageRow row, PkgVersion version)
    {
        _cts = new CancellationTokenSource();
        foreach (var r in _rows) r.SetBusy(true);
        _cancel.Visible = true;
        _progress.Visible = true;
        _progress.Value = 0;
        void Log(string m) => BeginInvoke(() => { _status.Text = m.Trim(); _log(m); });
        var progress = new Progress<(long Done, long? Total)>(p =>
        {
            _progress.Value = p.Total is > 0 ? (float)p.Done / p.Total.Value : 0;
            _status.Text = L.T($"Descargando {version.Label}: {Mb(p.Done)}") + (p.Total is > 0 ? $" / {Mb(p.Total.Value)}" : "");
        });

        try
        {
            await Task.Run(() => QuickAdd.Install(row.Package, version, _cfg, Log, progress, _cts.Token));
            Changed = true;
            if (row.Package.IsSite) SitesChanged = true;
            _status.Text = L.T($"{version.Label} instalado.");
        }
        catch (OperationCanceledException)
        {
            _status.Text = L.T("Descarga cancelada.");
            _log(L.T($"Quick add: descarga de {version.Label} cancelada."));
        }
        catch (Exception ex)
        {
            _status.Text = L.T($"No se pudo instalar {version.Label}: {ex.Message}");
            _log(_status.Text);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            _cancel.Visible = false;
            _progress.Visible = false;
            foreach (var r in _rows) r.SetBusy(false);
            row.RefreshInstalled();
        }
    }

    private static string Mb(long bytes) => $"{bytes / 1048576.0:0.0} MB";

    /// <summary>Una fila: nombre, descripción, versiones instaladas, selector de versión y botón Instalar.</summary>
    private sealed class PackageRow
    {
        private readonly QuickAddForm _form;
        private readonly Label _installed = new() { AutoSize = true, Font = Theme.Small, ForeColor = Theme.Success, Margin = new Padding(0, 3, 0, 0) };
        private readonly ModernSelect _select = new(250) { Enabled = false };
        private readonly ModernButton _install = new(L.T("Instalar"), Theme.GDownload, primary: true) { FixedWidth = 128, Enabled = false };
        private List<PkgVersion> _versions = [];
        private bool _busy;

        public Package Package { get; }
        public Panel Panel { get; }

        public PackageRow(QuickAddForm form, Package p)
        {
            _form = form;
            Package = p;
            _select.SetContent(L.T("Buscando..."), "");
            _install.SetContent(L.T("Instalar"), Theme.GDownload);
            _select.SelectionChanged += (_, _) => UpdateButton();
            _install.Click += async (_, _) =>
            {
                if (Selected is PkgVersion v) await _form.InstallAsync(this, v);
            };

            int controlsW = _select.Width + 8 + _install.Width;
            var labels = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty,
            };
            labels.Controls.Add(new Label { Text = p.Name, AutoSize = true, ForeColor = Theme.Text, Font = new Font("Segoe UI Semibold", 9.75f), Margin = Padding.Empty });
            labels.Controls.Add(new Label
            {
                Text = string.Format(L.T(p.Description), form._cfg.SiteHost(p.Id)), AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small,
                MaximumSize = new Size(InnerW - controlsW - 24, 0), Margin = new Padding(0, 2, 0, 0),
            });
            labels.Controls.Add(_installed);
            RefreshInstalled();

            // Altura fija con espacio para tres líneas de descripción.
            var labelH = labels.GetPreferredSize(Size.Empty).Height;
            int height = Math.Max(labelH, 36) + 22;
            Panel = new Panel { Size = new Size(InnerW, height), Margin = Padding.Empty };
            labels.Location = new Point(0, 11);
            var controls = new FlowLayoutPanel { WrapContents = false, Size = new Size(controlsW, 38), Margin = Padding.Empty };
            _select.Margin = new Padding(0, 0, 8, 0);
            _install.Margin = Padding.Empty;
            controls.Controls.AddRange([_select, _install]);
            controls.Location = new Point(InnerW - controlsW, (height - 38) / 2);
            Panel.Controls.AddRange([labels, controls]);
        }

        private PkgVersion? Selected => _versions.FirstOrDefault(v => v.Url == _select.SelectedKey);

        /// <summary>Versión recomendada para instalar sola: estable (no x.y.0 recién salida) y LTS si la hay.</summary>
        public PkgVersion? Recommended() =>
            _versions.FirstOrDefault(v => v.Label.Contains("LTS"))
            ?? _versions.FirstOrDefault(v => !v.Label.TrimEnd().EndsWith(".0"))
            ?? _versions.FirstOrDefault();

        public async Task LoadAsync()
        {
            try
            {
                _versions = await Task.Run(Package.Fetch);
                _select.Options.Clear();
                foreach (var v in _versions) _select.Options.Add((v.Url, v.Label));
                if (_versions.Count == 0) { _select.SetContent(L.T("No hay versiones"), ""); return; }
                _select.SelectedKey = _versions[0].Url;
                _select.Enabled = true;
            }
            catch (Exception)
            {
                _select.SetContent(L.T("Sin conexión"), "");
            }
            UpdateButton();
        }

        public void SetBusy(bool busy)
        {
            _busy = busy;
            _select.Enabled = !busy && _versions.Count > 0;
            UpdateButton();
        }

        public void RefreshInstalled()
        {
            var list = Package.Installed(_form._cfg);
            _installed.Text = list.Length == 0 ? "" : Package.Replaces ? L.T("Instalado") : L.T("Instalado: ") + string.Join(", ", list);
            _installed.Visible = list.Length > 0;
            UpdateButton();
        }

        private void UpdateButton()
        {
            var v = Selected;
            bool installed = v != null && Package.IsInstalled(_form._cfg, v);
            bool update = v != null && Package.Replaces && Package.Installed(_form._cfg).Length > 0;
            _install.Primary = !installed;
            _install.SetContent(installed ? L.T("Instalado") : update ? L.T("Actualizar") : L.T("Instalar"),
                installed ? Theme.GCheck : Theme.GDownload);
            _install.Enabled = v != null && !installed && !_busy;
        }
    }

    /// <summary>Barra de progreso fina y redondeada.</summary>
    private sealed class ProgressLine : Control
    {
        public float Value { get; set { field = Math.Clamp(value, 0, 1); Invalidate(); } }

        public ProgressLine()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prepare(g, this);
            using (var track = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), Height / 2f))
            using (var b = new SolidBrush(Theme.Subtle))
                g.FillPath(b, track);
            if (Value <= 0) return;
            using var bar = Theme.Round(new RectangleF(0, 0, Math.Max(Height, (Width - 1) * Value), Height - 1), Height / 2f);
            using var fill = new SolidBrush(Theme.Primary);
            g.FillPath(fill, bar);
        }
    }
}
