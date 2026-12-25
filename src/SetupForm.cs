namespace Servix;

/// <summary>Ventana del instalador (Servix-Setup-x.y.z.exe).</summary>
public sealed class SetupForm : Form
{
    private const int W = 520;
    private readonly ModernInput _folder = new(W - 56);
    private readonly ToggleSwitch _swDesktop = new() { Checked = true };
    private readonly ToggleSwitch _swStartMenu = new() { Checked = true };
    private readonly ToggleSwitch _swWindows = new();
    private readonly ToggleSwitch _swVc = new() { Checked = true };
    private readonly ToggleSwitch _swEssentials = new() { Checked = true };
    private readonly ModernButton _install = new(L.T("Instalar"), Theme.GDownload, primary: true);
    private readonly ModernButton _cancel = new(L.T("Cancelar"), "");
    private readonly Label _status = new() { AutoSize = false, Size = new Size(W, 40), ForeColor = Theme.Muted };
    private readonly FlowLayoutPanel _options = new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty,
    };
    private bool _done;

    public SetupForm()
    {
        Text = L.T($"Instalar Servix {L.Version}");
        Font = Theme.Body;
        BackColor = Theme.Card;
        ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = Theme.AppIcon();

        var stack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(28, 24, 28, 16),
        };
        var head = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 18) };
        head.Controls.Add(new PictureBox { Image = Theme.Logo(52), Size = new Size(52, 52), Margin = new Padding(0, 0, 14, 0) });
        var titles = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        titles.Controls.Add(new Label { Text = L.T($"Instalar Servix {L.Version}"), AutoSize = true, Font = new Font("Segoe UI Semibold", 15f), ForeColor = Theme.Text, Margin = Padding.Empty });
        titles.Controls.Add(new Label { Text = L.T("Entorno local para PHP, MySQL, Node.js y más."), AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(2, 2, 0, 0) });
        head.Controls.Add(titles);
        stack.Controls.Add(head);

        stack.Controls.Add(new Label { Text = L.T("Carpeta de instalación"), AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 6) });
        var folderRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 4) };
        _folder.Text = Installer.InstalledFolder() ?? Installer.DefaultFolder;
        _folder.Margin = Padding.Empty;
        var browse = new ModernButton("", Theme.GFolder) { Height = 36, Margin = new Padding(6, 0, 0, 0) };
        browse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = L.T("Carpeta de instalación"), UseDescriptionForTitle = true };
            if (dlg.ShowDialog(this) == DialogResult.OK)
                _folder.Text = Path.GetFileName(dlg.SelectedPath).Equals("Servix", StringComparison.OrdinalIgnoreCase)
                    ? dlg.SelectedPath : Path.Combine(dlg.SelectedPath, "Servix");
        };
        folderRow.Controls.AddRange([_folder, browse]);
        stack.Controls.Add(folderRow);
        stack.Controls.Add(new Label
        {
            Text = L.T("Ahí quedan el programa (app), tus proyectos (www), las bases de datos (data) y los programas (bin)."),
            AutoSize = true, MaximumSize = new Size(W, 0), Font = Theme.Small, ForeColor = Theme.Muted, Margin = new Padding(0, 0, 0, 14),
        });

        _options.Controls.Add(Option(L.T("Acceso directo en el escritorio"), null, _swDesktop));
        _options.Controls.Add(Option(L.T("Acceso en el menú Inicio"), null, _swStartMenu));
        _options.Controls.Add(Option(L.T("Iniciar con Windows"), L.T("Servix se abre minimizado junto al reloj."), _swWindows));
        _options.Controls.Add(Option(L.T("Runtimes de Visual C++"),
            Installer.NeedsVcRedist() ? L.T("Los necesitan Apache y PHP. Windows pedirá permiso.") : L.T("Ya están instalados en esta PC."), _swVc));
        _options.Controls.Add(Option(L.T("Descargar lo básico al abrir"), L.T("Apache, PHP, MySQL, Mailpit y Composer, desde sus sitios oficiales (~350 MB)."), _swEssentials));
        if (!Installer.NeedsVcRedist()) { _swVc.Checked = false; _swVc.Enabled = false; }
        stack.Controls.Add(_options);

        _status.Margin = new Padding(0, 10, 0, 6);
        stack.Controls.Add(_status);
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        buttons.Controls.AddRange([_cancel, _install]);
        _install.Margin = Padding.Empty;
        buttons.Margin = new Padding(W - _cancel.Width - 8 - _install.Width, 0, 0, 0);
        stack.Controls.Add(buttons);
        Controls.Add(stack);
        ClientSize = new Size(W + 56, stack.GetPreferredSize(Size.Empty).Height + 10);

        _cancel.Click += (_, _) => Close();
        _install.Click += async (_, _) => await Run();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WindowStyle.Apply(this);
    }

    private static Control Option(string title, string? description, ToggleSwitch sw)
    {
        var labels = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
        labels.Controls.Add(new Label { Text = title, AutoSize = true, ForeColor = Theme.Text, Margin = Padding.Empty });
        if (description != null)
            labels.Controls.Add(new Label
            {
                Text = description, AutoSize = true, MaximumSize = new Size(W - 80, 0), Font = Theme.Small, ForeColor = Theme.Muted,
                Margin = new Padding(0, 2, 0, 0),
            });
        var h = Math.Max(labels.GetPreferredSize(Size.Empty).Height, sw.Height) + 14;
        var row = new Panel { Size = new Size(W, h), Margin = Padding.Empty };
        labels.Location = new Point(0, (h - labels.GetPreferredSize(Size.Empty).Height) / 2);
        sw.Location = new Point(W - sw.Width, (h - sw.Height) / 2);
        row.Controls.AddRange([labels, sw]);
        return row;
    }

    private async Task Run()
    {
        if (_done) { Close(); return; }
        var folder = _folder.Text.Trim();
        if (folder.Length < 4 || !Path.IsPathRooted(folder)) { _status.ForeColor = Theme.Danger; _status.Text = L.T("Elige una carpeta válida, por ejemplo C:\\Servix."); return; }

        _install.Enabled = _cancel.Enabled = _folder.Enabled = _options.Enabled = false;
        _status.ForeColor = Theme.Muted;
        var o = new Installer.Options(folder, _swDesktop.Checked, _swStartMenu.Checked, _swWindows.Checked, _swVc.Checked, _swEssentials.Checked);
        try
        {
            await Installer.InstallAsync(o, m => BeginInvoke(() => _status.Text = m));
            _done = true;
            _status.ForeColor = Theme.Success;
            _status.Text = "✓  " + L.T("Servix quedó instalado. Se abrirá ahora.");
            await Task.Delay(1200);
            var exe = Path.Combine(folder, "app", "Servix.exe");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, o.Essentials ? "--first-run" : "") { UseShellExecute = false });
            Close();
        }
        catch (Exception ex)
        {
            _status.ForeColor = Theme.Danger;
            _status.Text = L.T("No se pudo instalar: ") + ex.Message;
            _install.Enabled = _cancel.Enabled = _folder.Enabled = _options.Enabled = true;
        }
    }
}
