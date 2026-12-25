namespace Servix;

/// <summary>Administrador de certificados: estado de la autoridad Servix y del certificado de sitios.</summary>
public sealed class CertManagerForm : Form
{
    private const int W = 560;
    private readonly Action<string> _log;
    private readonly Func<Task> _reloadWeb;
    private readonly Func<IEnumerable<string>> _hosts;
    private readonly FlowLayoutPanel _stack = new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
        Padding = new Padding(24, 20, 24, 16),
    };

    public CertManagerForm(Action<string> log, Func<Task> reloadWeb, Func<IEnumerable<string>> hosts)
    {
        _log = log;
        _reloadWeb = reloadWeb;
        _hosts = hosts;
        Text = L.T("Certificados SSL");
        Font = Theme.Body;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Icon = Theme.AppIcon();
        ClientSize = new Size(W + 48, 600);
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Controls.Add(_stack);
        Build();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WindowStyle.Apply(this);
    }

    private static Label Text2(string text, Font? font = null, Color? color = null, int top = 0) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(W - 40, 0), Font = font ?? Theme.Body,
        ForeColor = color ?? Theme.Text, Margin = new Padding(0, top, 0, 0),
    };

    private static CardPanel Card(string title, params Control[] content)
    {
        var card = new CardPanel
        {
            Width = W, MinimumSize = new Size(W, 0), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(20, 16, 20, 16), Margin = new Padding(0, 0, 0, 14),
        };
        var inner = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty,
            Location = new Point(20, 16),
        };
        inner.Controls.Add(Text2(title.ToUpperInvariant(), new Font("Segoe UI Semibold", 8.5f), Theme.Muted));
        inner.Controls.AddRange(content);
        card.Controls.Add(inner);
        return card;
    }

    private static FlowLayoutPanel Buttons(params ModernButton[] buttons)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 12, 0, 0) };
        row.Controls.AddRange(buttons);
        return row;
    }

    /// <summary>Avisa si el certificado no incluye la IP de tu red (por ejemplo, porque es anterior).</summary>
    private static Label IpNote(Ssl.Info info)
    {
        var ip = Ssl.PrimaryIp();
        if (ip == null || !info.SiteExists)
            return Text2(L.T("Incluye la IP de tu red: puedes abrir tus sitios desde otro equipo por https."), Theme.Small, Theme.Muted, 6);
        return info.SiteNames.Contains(ip)
            ? Text2(L.T($"Incluye la IP de tu red: puedes abrir tus sitios desde otro equipo con https://{ip}"), Theme.Small, Theme.Muted, 6)
            : Text2("⚠  " + L.T($"Este certificado no incluye la IP de tu red ({ip}). Pulsa Regenerar para agregarla."),
                new Font("Segoe UI Semibold", 8.5f), Theme.Warn, 6);
    }

    private void Build()
    {
        _stack.SuspendLayout();
        _stack.Controls.Clear();
        var info = Ssl.Describe();

        _stack.Controls.Add(Text2(L.T("Certificados SSL"), new Font("Segoe UI Semibold", 14f)));
        _stack.Controls.Add(Text2(L.T("Servix crea su propia autoridad de certificados para que tus sitios .test abran por https sin advertencias."),
            color: Theme.Muted, top: 2));
        _stack.Controls[^1].Margin = new Padding(0, 2, 0, 16);

        // ── Autoridad
        var trusted = info.CaTrusted;
        var status = Text2(!info.CaExists ? L.T("Todavía no se creó (se crea al activar el candado SSL).")
                : trusted ? "✓  " + L.T("Windows confía en ella: Chrome y Edge no muestran advertencias.")
                : "✗  " + L.T("Windows no confía en ella: el navegador mostrará 'conexión no segura'."),
            new Font("Segoe UI Semibold", 9.75f), !info.CaExists ? Theme.Muted : trusted ? Theme.Success : Theme.Danger, 6);
        var caDetails = Text2(info.CaExists
            ? L.T($"Vence: {info.CaExpires:d}    Huella: {info.CaThumbprint?[..16]}…")
            : "", Theme.Small, Theme.Muted, 4);

        var trust = new ModernButton(trusted ? L.T("Dejar de confiar") : L.T("Confiar en Windows"), trusted ? Theme.GUnlock : Theme.GLock, primary: !trusted);
        trust.Click += (_, _) =>
        {
            if (trusted)
            {
                if (Ssl.Untrust()) _log(L.T("SSL: Windows ya no confía en la autoridad de Servix."));
            }
            else Ssl.EnsureCa(trust: true, _log); // Windows pide confirmación
            Build();
        };
        var export = new ModernButton(L.T("Exportar..."), Theme.GOpen) { Enabled = info.CaExists };
        export.Click += (_, _) =>
        {
            using var dlg = new SaveFileDialog
            {
                Title = L.T("Exportar la autoridad de Servix"), FileName = "servix-ca.crt",
                Filter = L.T("Certificado (*.crt)|*.crt"),
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            File.Copy(Ssl.CaCert, dlg.FileName, overwrite: true);
            _log(L.T($"SSL: autoridad exportada a {dlg.FileName}."));
        };
        _stack.Controls.Add(Card(L.T("Autoridad Servix"), status, caDetails,
            Text2(L.T("Para el celular o Firefox: exporta la autoridad e instálala ahí (en Android: Ajustes → Seguridad → Instalar certificado; en iPhone: ábrela y confía en ella en Ajustes → General → Información)."),
                Theme.Small, Theme.Muted, 8),
            Buttons(trust, export)));

        // ── Certificado de sitios
        var names = info.SiteNames.Where(n => !n.StartsWith("*.")).ToArray();
        var siteText = info.SiteExists
            ? L.T($"Vence: {info.SiteExpires:d}. Se renueva solo 30 días antes.")
            : L.T("Todavía no existe: se genera al encender Apache o Nginx con el candado activado.");
        var regen = new ModernButton(L.T("Regenerar"), Theme.GRefresh);
        regen.Click += async (_, _) =>
        {
            regen.Enabled = false;
            // Se crea al momento (aunque el candado esté desactivado) y se recarga el servidor web si está encendido.
            Ssl.ResetSiteCert();
            Ssl.EnsureSiteCert(_hosts(), _log);
            await _reloadWeb();
            Build();
        };
        var open = new ModernButton(L.T("Abrir carpeta"), Theme.GFolder);
        open.Click += (_, _) => { Directory.CreateDirectory(Ssl.Folder); Proc.Open(Ssl.Folder); };
        _stack.Controls.Add(Card(L.T("Certificado de sitios"),
            Text2(siteText, color: Theme.Text, top: 6),
            Text2(names.Length == 0 ? "" : L.T("Sirve para: ") + string.Join(", ", names), Theme.Small, Theme.Muted, 6),
            IpNote(info),
            Buttons(regen, open)));

        var close = new ModernButton(L.T("Cerrar"), "", primary: true);
        close.Margin = new Padding(W - close.Width, 0, 0, 0); // alineado con el borde derecho de las tarjetas
        close.Click += (_, _) => Close();
        _stack.Controls.Add(close);
        _stack.ResumeLayout();
        ClientSize = new Size(W + 48, Math.Min(720, _stack.PreferredSize.Height + 10));
    }
}
