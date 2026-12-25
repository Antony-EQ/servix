using System.Drawing.Drawing2D;
using QRCoder;

namespace Servix;

/// <summary>Muestra el enlace público de un sitio compartido, con código QR para abrirlo en el celular.</summary>
public sealed class ShareForm : Form
{
    private const int W = 460;            // ancho interior
    private const int Pad = 28;

    private readonly Label _title = new();
    private readonly Label _url = new();
    private readonly QrBox _qr = new();
    private readonly Label _status = new();
    private readonly ModernButton _copy = new(L.T("Copiar enlace"), Theme.GCopy, primary: true);
    private readonly ModernButton _open = new(L.T("Abrir"), Theme.GOpen);
    private readonly ModernButton _stop = new(L.T("Dejar de compartir"), Theme.GClose);
    private readonly ModernButton _close = new(L.T("Cerrar"), "", primary: true);
    private string? _link;
    private bool _failed; // con error: sin QR y solo el botón Cerrar

    /// <summary>El usuario pulsó "Dejar de compartir".</summary>
    public bool StopRequested { get; private set; }

    /// <param name="lan">Para abrir el sitio en el móvil (red local) en vez de compartirlo en internet.</param>
    public ShareForm(string host, bool lan = false)
    {
        Text = lan ? L.T($"Abrir {host} en el móvil") : L.T($"Compartir {host}");
        if (lan) _stop.SetContent(L.T("Dejar de abrir en el móvil"), Theme.GClose);
        Font = Theme.Body;
        BackColor = Theme.Card;
        ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Icon = Theme.AppIcon();
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };

        _title.Text = host;
        _title.Font = new Font("Segoe UI Semibold", 13f);
        _title.ForeColor = Theme.Text;
        _url.Text = L.T("Conectando...");
        _url.Font = new Font("Segoe UI Semibold", 10.5f);
        _url.ForeColor = Theme.Muted;
        _url.Cursor = Cursors.Hand;
        _status.ForeColor = Theme.Muted;
        _status.Text = L.T("Creando un enlace público. Puede tardar unos segundos.");
        foreach (var l in new[] { _title, _url, _status })
        {
            l.AutoSize = false;
            l.TextAlign = ContentAlignment.TopCenter;
        }
        _copy.Enabled = _open.Enabled = false;
        _close.Visible = false;

        Controls.AddRange([_title, _url, _qr, _status, _copy, _open, _stop, _close]);

        _stop.Click += (_, _) => { StopRequested = true; Close(); };
        _close.Click += (_, _) => Close();
        _url.Click += (_, _) => { if (_link != null) Proc.Open(_link); };
        _open.Click += (_, _) => { if (_link != null) Proc.Open(_link); };
        _copy.Click += (_, _) =>
        {
            if (_link == null) return;
            try { Clipboard.SetText(_link); _copy.SetContent(L.T("¡Copiado!"), Theme.GCheck); Layout2(); }
            catch { /* portapapeles ocupado */ }
        };
        Layout2();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WindowStyle.Apply(this);
    }

    /// <summary>Coloca todo a mano, centrado; la altura depende de si se muestra el QR.</summary>
    private void Layout2()
    {
        int y = 22;
        _title.SetBounds(Pad, y, W, 30); y += 32;
        _url.SetBounds(Pad, y, W, 24); y += 34;
        if (!_failed)
        {
            _qr.SetBounds(Pad + (W - 220) / 2, y, 220, 220);
            y += 232;
        }
        var statusH = TextRenderer.MeasureText(_status.Text, _status.Font, new Size(W, 0), TextFormatFlags.WordBreak).Height + 6;
        _status.SetBounds(Pad, y, W, statusH);
        y += statusH + 14;

        // No se usa Visible para decidir: antes de mostrarse la ventana, Visible siempre es false.
        var buttons = _failed ? new List<ModernButton> { _close } : [_copy, _open, _stop];
        int total = buttons.Sum(b => b.Width) + 8 * (buttons.Count - 1);
        int x = Pad + (W - total) / 2;
        foreach (var b in buttons) { b.Location = new Point(x, y); x += b.Width + 8; }
        y += _copy.Height + 22;
        ClientSize = new Size(W + Pad * 2, y);
    }

    public void ShowUrl(string url, string? status = null)
    {
        _link = url;
        _url.Text = url.Replace("https://", "").Replace("http://", "").TrimEnd('/');
        _url.ForeColor = Theme.Primary;
        using (var gen = new QRCodeGenerator())
        using (var data = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.M))
        using (var ms = new MemoryStream(new PngByteQRCode(data).GetGraphic(10)))
            _qr.Image = Image.FromStream(ms);
        _status.Text = status ?? (L.T("Enlace copiado. Escanea el código con tu celular o envíalo a quien quieras.") + "\n" +
                       L.T("Funciona mientras Servix y el servidor web estén encendidos."));
        _copy.Enabled = _open.Enabled = true;
        try { Clipboard.SetText(url); } catch { /* portapapeles ocupado */ }
        Layout2();
    }

    public void ShowError(string message)
    {
        _url.Text = L.T("No se pudo compartir");
        _url.ForeColor = Theme.Danger;
        _url.Cursor = Cursors.Default;
        _status.Text = message;
        _failed = true;
        _qr.Visible = false;
        _copy.Visible = _open.Visible = _stop.Visible = false;
        _close.Visible = true;
        Layout2();
    }

    /// <summary>Recuadro del QR: mientras no hay enlace muestra un marcador en lugar de un hueco blanco.</summary>
    private sealed class QrBox : Control
    {
        public Image? Image { get; set { field?.Dispose(); field = value; Invalidate(); } }

        public QrBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prepare(g, this);
            if (Image != null)
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImage(Image, ClientRectangle);
                return;
            }
            using var path = Theme.Round(new RectangleF(1, 1, Width - 3, Height - 3), 12);
            using (var fill = new SolidBrush(Theme.Subtle)) g.FillPath(fill, path);
            using (var pen = new Pen(Theme.Border) { DashStyle = DashStyle.Dash }) g.DrawPath(pen, path);
            Theme.Draw(g, L.T("Aquí aparecerá el código QR"), Theme.Small, Theme.Muted, ClientRectangle,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }
    }
}
