using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Servix;

/// <summary>Colores, fuentes e iconos del diseño.</summary>
public static class Theme
{
    // Paleta: clara por defecto; Init() la cambia a oscura (antes de crear cualquier ventana).
    public static Color Bg { get; private set; } = Color.FromArgb(244, 246, 250);
    public static Color Card { get; private set; } = Color.White;
    public static Color Border { get; private set; } = Color.FromArgb(227, 232, 239);
    public static Color Text { get; private set; } = Color.FromArgb(15, 23, 42);
    public static Color Muted { get; private set; } = Color.FromArgb(100, 116, 139);
    public static Color Subtle { get; private set; } = Color.FromArgb(241, 245, 249);
    public static Color Primary { get; private set; } = Color.FromArgb(37, 99, 235);
    public static Color PrimaryHover { get; private set; } = Color.FromArgb(29, 78, 216);
    public static Color Success { get; private set; } = Color.FromArgb(22, 163, 74);
    public static Color Danger { get; private set; } = Color.FromArgb(220, 38, 38);
    public static Color Warn { get; private set; } = Color.FromArgb(217, 119, 6);
    public static Color Off { get; private set; } = Color.FromArgb(203, 213, 225);
    public static Color LogBg { get; private set; } = Color.FromArgb(15, 23, 42);
    public static Color LogText { get; private set; } = Color.FromArgb(203, 213, 225);

    public static bool Dark { get; private set; }

    /// <summary>¿Windows usa el tema oscuro para las aplicaciones?</summary>
    public static bool WindowsIsDark()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch { return false; }
    }

    /// <summary>Elige la paleta: "light", "dark" o "auto" (la de Windows). Se llama una vez al iniciar.</summary>
    public static void Init(string? mode)
    {
        Dark = mode switch { "dark" => true, "light" => false, _ => WindowsIsDark() };
        if (!Dark) return;
        Bg = Color.FromArgb(13, 17, 26);
        Card = Color.FromArgb(24, 30, 42);
        Border = Color.FromArgb(44, 53, 70);
        Text = Color.FromArgb(226, 232, 240);
        Muted = Color.FromArgb(148, 163, 184);
        Subtle = Color.FromArgb(33, 41, 56);
        Primary = Color.FromArgb(59, 130, 246);
        PrimaryHover = Color.FromArgb(96, 150, 250);
        Success = Color.FromArgb(34, 197, 94);
        Danger = Color.FromArgb(248, 113, 113);
        Warn = Color.FromArgb(245, 158, 11);
        Off = Color.FromArgb(71, 85, 105);
        LogBg = Color.FromArgb(9, 12, 19);
        LogText = Color.FromArgb(203, 213, 225);
    }

    /// <summary>Color suave de fondo a partir de otro (sobre blanco en el tema claro, sobre la tarjeta en el oscuro).</summary>
    public static Color Tint(Color c, float amount) => Dark ? Mix(c, Card, Math.Min(amount, .8f)) : Mix(c, Color.White, amount);

    /// <summary>Versión más legible de un color para texto (más oscura en el tema claro, más clara en el oscuro).</summary>
    public static Color Shade(Color c, float amount) => Mix(c, Dark ? Color.White : Color.Black, amount);

    public static readonly Font Body = new("Segoe UI", 9.5f);
    public static readonly Font Small = new("Segoe UI", 8.5f);
    public static readonly Font Semibold = new("Segoe UI Semibold", 10.5f);
    public static readonly Font CardTitle = new("Segoe UI Semibold", 12f);
    public static readonly Font Title = new("Segoe UI Semibold", 17f);
    public static readonly Font Mono = new("Cascadia Mono", 9f);

    private static readonly string IconFamily =
        FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
    public static readonly Font Icons = new(IconFamily, 11f);
    public static readonly Font IconsSmall = new(IconFamily, 9f);

    // Glifos de Segoe Fluent Icons / MDL2
    public const string GPlay = "", GStop = "", GGlobe = "", GDatabase = "",
        GMail = "", GTerminal = "", GFolder = "", GRefresh = "",
        GSettings = "", GOpen = "";

    public static readonly string GLock = char.ConvertFromUtf32(0xE72E), GUnlock = char.ConvertFromUtf32(0xE785),
        GChevron = char.ConvertFromUtf32(0xE70D), GCheck = char.ConvertFromUtf32(0xE73E),
        GEdit = char.ConvertFromUtf32(0xE70F), GReload = char.ConvertFromUtf32(0xE72C),
        GMenu = char.ConvertFromUtf32(0xE700), GDownload = char.ConvertFromUtf32(0xE896),
        GCopy = char.ConvertFromUtf32(0xE8C8), GClose = char.ConvertFromUtf32(0xE711),
        GWarn = char.ConvertFromUtf32(0xE7BA), GPause = char.ConvertFromUtf32(0xE769),
        GDelete = char.ConvertFromUtf32(0xE74D), GLog = char.ConvertFromUtf32(0xE9F9);

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static Color Mix(Color c, Color with, float amount) => Color.FromArgb(
        (int)(c.R + (with.R - c.R) * amount), (int)(c.G + (with.G - c.G) * amount), (int)(c.B + (with.B - c.B) * amount));

    public static void Prepare(Graphics g, Control c)
    {
        g.Clear(c.Parent?.BackColor ?? Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
    }

    public static void Draw(Graphics g, string text, Font font, Color color, Rectangle r,
        TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter) =>
        TextRenderer.DrawText(g, text, font, r, color, flags | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

    /// <summary>Logotipo "Rack S": cuadro azul con una S de tres barras y un punto verde de encendido.</summary>
    public static Bitmap Logo(int size)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.ScaleTransform(size / 100f, size / 100f);
        using (var tile = Round(new RectangleF(0, 0, 100, 100), 24))
        using (var bg = new LinearGradientBrush(new RectangleF(0, 0, 100, 100),
            Color.FromArgb(59, 130, 246), Color.FromArgb(29, 78, 216), 45f))
            g.FillPath(bg, tile);

        // En tamaños de bandeja el trazo se engrosa un poco para que se siga leyendo.
        var small = size <= 24;
        using var s = new GraphicsPath();
        s.AddLine(62, 31, 41, 31);
        s.AddArc(31.5f, 31, 19, 19, 270, -180);
        s.AddLine(41, 50, 59, 50);
        s.AddArc(49.5f, 50, 19, 19, 270, 180);
        s.AddLine(59, 69, 34, 69);
        using var pen = new Pen(Color.White, small ? 13.5f : 11f)
        {
            StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
        };
        g.DrawPath(pen, s);
        var r = small ? 7.5f : 6f;
        using var led = new SolidBrush(Color.FromArgb(34, 197, 94));
        g.FillEllipse(led, 76 - r, 31 - r, r * 2, r * 2);
        return bmp;
    }

    /// <summary>Icono con varios tamaños (16 a 256) generado a partir del logotipo.</summary>
    public static Icon AppIcon(int? size = null)
    {
        using var ms = new MemoryStream();
        WriteIco(ms);
        ms.Position = 0;
        return size is int n ? new Icon(ms, n, n) : new Icon(ms);
    }

    public static void WriteIco(Stream output)
    {
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
        // 256 va en PNG; los demás en DIB de 32 bits, el formato que entiende cualquier lector de iconos.
        var pngs = sizes.Select(n =>
        {
            using var b = Logo(n);
            using var m = new MemoryStream();
            if (n >= 256) { b.Save(m, System.Drawing.Imaging.ImageFormat.Png); return m.ToArray(); }
            using var bw = new BinaryWriter(m);
            bw.Write(40); bw.Write(n); bw.Write(n * 2); bw.Write((short)1); bw.Write((short)32);
            bw.Write(0); bw.Write(n * n * 4); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
            for (var y = n - 1; y >= 0; y--)
                for (var x = 0; x < n; x++)
                {
                    var c = b.GetPixel(x, y);
                    bw.Write(c.B); bw.Write(c.G); bw.Write(c.R); bw.Write(c.A);
                }
            bw.Write(new byte[((n + 31) / 32) * 4 * n]); // máscara AND vacía (la transparencia va en el alfa)
            bw.Flush();
            return m.ToArray();
        }).ToArray();
        using var w = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        var offset = 6 + 16 * sizes.Length;
        for (var i = 0; i < sizes.Length; i++)
        {
            var d = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);
            w.Write(d); w.Write(d); w.Write((byte)0); w.Write((byte)0);
            w.Write((short)1); w.Write((short)32);
            w.Write(pngs[i].Length); w.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }
}

/// <summary>Panel con esquinas redondeadas y borde suave.</summary>
public class CardPanel : Panel
{
    public int Radius { get; set; } = 12;
    public Color BorderColor { get; set; } = Theme.Border;

    public CardPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
        Padding = new Padding(16);
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.Prepare(e.Graphics, this);
        using var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Radius);
        using var fill = new SolidBrush(BackColor);
        using var pen = new Pen(BorderColor);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(pen, path);
    }
}

/// <summary>Botón plano redondeado con icono. Primario (azul) o secundario (blanco con borde).</summary>
public class ModernButton : Control
{
    private bool _hover, _down;
    public bool Primary { get; set; }
    public string Glyph { get; private set; }

    public ModernButton(string text, string glyph, bool primary = false)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = Theme.Body;
        Primary = primary;
        Cursor = Cursors.Hand;
        Height = 38;
        Margin = new Padding(0, 0, 8, 0);
        Glyph = glyph;
        SetContent(text, glyph);
    }

    /// <summary>Icono a la derecha (p. ej. flecha de un desplegable).</summary>
    public string Trailing { get; set; } = "";

    /// <summary>Mantiene el aspecto "resaltado" (p. ej. mientras su menú está abierto).</summary>
    public bool Active { get; set { field = value; Invalidate(); } }

    /// <summary>Si es mayor que 0, el botón no cambia de ancho al cambiar el texto.</summary>
    public int FixedWidth { get; set; }

    public void SetContent(string text, string glyph)
    {
        Text = text;
        Glyph = glyph;
        if (FixedWidth > 0) { Width = FixedWidth; Invalidate(); return; }
        int textW = string.IsNullOrEmpty(text) ? 0 : TextRenderer.MeasureText(text, Font).Width;
        Width = string.IsNullOrEmpty(text) ? 40
            : 16 + (glyph.Length > 0 ? 26 : 0) + textW + (Trailing.Length > 0 ? 30 : 0) + 16;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Prepare(g, this);

        bool hot = (_hover || Active) && Enabled;
        Color fill, fore, border, icon;
        if (Primary)
        {
            fill = _down ? Theme.Mix(Theme.PrimaryHover, Color.Black, .1f) : hot ? Theme.PrimaryHover : Theme.Primary;
            fore = icon = Color.White;
            border = fill;
        }
        else
        {
            // Secundario: al pasar el mouse, borde azul y fondo azul muy suave.
            fill = _down ? Theme.Tint(Theme.Primary, .86f)
                 : hot ? Theme.Tint(Theme.Primary, .95f) : Theme.Card;
            fore = Theme.Text;
            icon = hot ? Theme.Primary : Theme.Text;
            border = hot ? Theme.Primary : Theme.Border;
        }
        if (!Enabled)
        {
            fill = Theme.Mix(fill, Theme.Bg, .5f);
            fore = icon = Theme.Mix(fore, Theme.Bg, .55f);
        }

        using (var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 8))
        using (var b = new SolidBrush(fill))
        using (var p = new Pen(border, hot && !Primary ? 1.5f : 1f))
        {
            g.FillPath(b, path);
            g.DrawPath(p, path);
        }

        if (Trailing.Length > 0)
            Theme.Draw(g, Trailing, Theme.IconsSmall, hot ? Theme.Primary : Theme.Muted,
                new Rectangle(Width - 32, 0, 20, Height), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        if (string.IsNullOrEmpty(Text))
        {
            Theme.Draw(g, Glyph, Theme.Icons, icon, ClientRectangle,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        // Selectores (con flecha): contenido a la izquierda. Botones normales: icono + texto centrados juntos.
        int textW = TextRenderer.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
        int contentW = (Glyph.Length > 0 ? 26 : 0) + textW;
        int x = Trailing.Length > 0 ? 16 : Math.Max(8, (Width - contentW) / 2);
        if (Glyph.Length > 0)
        {
            Theme.Draw(g, Glyph, Theme.Icons, icon, new Rectangle(x, 0, 20, Height));
            x += 26;
        }
        Theme.Draw(g, Text, Font, fore, new Rectangle(x, 0, Width - x - (Trailing.Length > 0 ? 34 : 4), Height));
    }
}

/// <summary>Etiqueta tipo "píldora" con punto de color (estado general).</summary>
/// <summary>Etiqueta pequeña y redondeada para la versión junto al título.</summary>
public class VersionBadge : Control
{
    public VersionBadge(string text)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Font = Theme.Small;
        Text = text;
        Size = new Size(TextRenderer.MeasureText(text, Font).Width + 14, 22);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Prepare(g, this);
        using (var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), (Height - 1) / 2f))
        using (var b = new SolidBrush(Theme.Tint(Theme.Primary, .9f)))
            g.FillPath(b, path);
        Theme.Draw(g, Text, Font, Theme.Primary, ClientRectangle, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

public class StatusPill : Control
{
    private Color _color = Theme.Muted;

    public StatusPill()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = Theme.Small;
        Height = 28;
        Margin = new Padding(0, 6, 10, 0);
    }

    public void Set(string text, Color color)
    {
        if (Text == text && _color == color) return;
        Text = text;
        _color = color;
        Width = 34 + TextRenderer.MeasureText(text, Font).Width + 12;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Prepare(g, this);
        using (var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), (Height - 1) / 2f))
        using (var b = new SolidBrush(Theme.Tint(_color, .88f)))
            g.FillPath(b, path);
        using (var dot = new SolidBrush(_color))
            g.FillEllipse(dot, 13, Height / 2f - 4, 8, 8);
        Theme.Draw(g, Text, Font, Theme.Shade(_color, .25f), new Rectangle(28, 0, Width - 32, Height));
    }
}

/// <summary>Tarjeta de servicio: icono, nombre, versión, estado, puerto e interruptor.</summary>
public class ServiceCard : Control
{
    private string _version = "", _port = "";
    private bool _running, _busy, _hoverToggle;
    private int _hoverAction = -1;
    private readonly ToolTip _tip = new() { InitialDelay = 300 };
    public string Title { get; }
    public string Initial { get; }
    public Color Accent { get; }
    public event EventHandler? ToggleClicked;

    /// <summary>Botones de icono junto al interruptor (p. ej. SSL, Recargar).</summary>
    public List<CardAction> Actions { get; } = [];

    private Rectangle ActionRect(int i) =>
        new(ToggleRect.Left - 12 - (Actions.Count - i) * 34, 21, 30, 28);

    private int ActionAt(Point p)
    {
        for (int i = 0; i < Actions.Count; i++)
            if (ActionRect(i).Contains(p)) return i;
        return -1;
    }

    public ServiceCard(string title, string initial, Color accent)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Title = title;
        Initial = initial;
        Accent = accent;
        MinimumSize = new Size(200, 128);
    }

    public string Version { get => _version; set { _version = value; Invalidate(); } }
    public string PortText { get => _port; set { _port = value; Invalidate(); } }
    public bool Running { get => _running; set { if (_running != value) { _running = value; Invalidate(); } } }
    public bool Busy { get => _busy; set { if (_busy != value) { _busy = value; Invalidate(); } } }

    private Rectangle ToggleRect => new(Width - 16 - 46, 22, 46, 26);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool over = ToggleRect.Contains(e.Location) && !_busy;
        int action = _busy ? -1 : ActionAt(e.Location);
        if (over != _hoverToggle || action != _hoverAction)
        {
            _hoverToggle = over;
            if (action != _hoverAction)
                _tip.SetToolTip(this, action >= 0 ? Actions[action].Tip() : "");
            _hoverAction = action;
            Cursor = over || action >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hoverToggle = false;
        _hoverAction = -1;
        _tip.SetToolTip(this, "");
        Cursor = Cursors.Default;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && !_busy && Enabled)
        {
            if (ToggleRect.Contains(e.Location)) ToggleClicked?.Invoke(this, EventArgs.Empty);
            else if (ActionAt(e.Location) is int i and >= 0) Actions[i].OnClick();
        }
        base.OnMouseClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Prepare(g, this);

        // Tarjeta
        using (var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 12))
        using (var b = new SolidBrush(Theme.Card))
        using (var p = new Pen(_running ? Theme.Tint(Theme.Success, .6f) : Theme.Border))
        {
            g.FillPath(b, path);
            g.DrawPath(p, path);
        }

        // Icono circular con inicial
        var icon = new Rectangle(16, 18, 42, 42);
        using (var b = new SolidBrush(Theme.Tint(Accent, .86f)))
            g.FillEllipse(b, icon);
        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        using (var fb = new SolidBrush(Accent))
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var r = new RectangleF(icon.X, icon.Y + 1, icon.Width, icon.Height);
            g.DrawString(Initial, Theme.CardTitle, fb, r, sf);
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        }

        // Botones de icono
        for (int i = 0; i < Actions.Count; i++)
        {
            var a = Actions[i];
            var r = ActionRect(i);
            bool hover = i == _hoverAction;
            bool active = a.Active();
            if (hover || active)
            {
                var bg = hover ? Theme.Tint(Theme.Primary, .92f) : Theme.Tint(Theme.Success, .9f);
                using var path = Theme.Round(new RectangleF(r.X, r.Y, r.Width, r.Height), 7);
                using var b = new SolidBrush(bg);
                g.FillPath(b, path);
            }
            var color = _busy ? Theme.Off : hover ? Theme.Primary : active ? Theme.Success : Theme.Muted;
            Theme.Draw(g, a.Glyph(), Theme.Icons, color, r,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        // Nombre y versión
        int textW = (Actions.Count > 0 ? ActionRect(0).Left : ToggleRect.Left) - 72 - 8;
        Theme.Draw(g, Title, Theme.CardTitle, Theme.Text, new Rectangle(70, 16, textW, 24));
        var versionText = _version.StartsWith('(') ? L.T("No instalado (usa Quick add)") : "v" + _version;
        Theme.Draw(g, versionText, Theme.Small, Theme.Muted, new Rectangle(70, 40, textW, 20));

        // Interruptor
        var t = ToggleRect;
        var on = _running;
        var trackColor = _busy ? Theme.Warn : on ? Theme.Success : Theme.Off;
        if (_hoverToggle) trackColor = Theme.Mix(trackColor, Color.Black, .08f);
        using (var path = Theme.Round(new RectangleF(t.X, t.Y, t.Width, t.Height), t.Height / 2f))
        using (var b = new SolidBrush(trackColor))
            g.FillPath(b, path);
        int knob = t.Height - 6;
        int kx = on ? t.Right - knob - 3 : t.X + 3;
        if (_busy) kx = t.X + (t.Width - knob) / 2;
        using (var shadow = new SolidBrush(Color.FromArgb(40, 0, 0, 0)))
            g.FillEllipse(shadow, kx, t.Y + 4, knob, knob);
        g.FillEllipse(Brushes.White, kx, t.Y + 3, knob, knob);

        // Separador
        int lineY = Height - 44;
        using (var p = new Pen(Theme.Subtle))
            g.DrawLine(p, 16, lineY, Width - 16, lineY);

        // Estado
        var (stText, stColor) = _busy ? (L.T("Trabajando…"), Theme.Warn)
            : on ? (L.T("En ejecución"), Theme.Success) : (L.T("Detenido"), Theme.Muted);
        int rowY = lineY + 1;
        using (var b = new SolidBrush(stColor))
            g.FillEllipse(b, 16, rowY + 17, 8, 8);
        Theme.Draw(g, stText, Theme.Small, stColor, new Rectangle(30, rowY, 140, 42));

        // Puerto (chip)
        var portText = L.T("Puerto ") + _port;
        int pw = TextRenderer.MeasureText(portText, Theme.Small).Width + 18;
        var chip = new RectangleF(Width - 16 - pw, rowY + 10, pw, 22);
        using (var path = Theme.Round(chip, 6))
        using (var b = new SolidBrush(Theme.Subtle))
            g.FillPath(b, path);
        Theme.Draw(g, portText, Theme.Small, Theme.Muted, Rectangle.Round(chip),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

/// <summary>Botón de icono dentro de una tarjeta de servicio.</summary>
public class CardAction
{
    public required Func<string> Glyph { get; init; }
    public required Func<string> Tip { get; init; }
    public Func<bool> Active { get; init; } = () => false;
    public required Action OnClick { get; init; }
}

/// <summary>Menús desplegables con el mismo estilo (blanco, borde suave, resaltado azul redondeado).</summary>
public class ModernMenuRenderer : ToolStripProfessionalRenderer
{
    public ModernMenuRenderer() : base(new Colors()) { RoundedEdges = false; }

    public static void Apply(ToolStripDropDown menu)
    {
        menu.Renderer = new ModernMenuRenderer();
        menu.Font = Theme.Body;
        menu.Padding = new Padding(4, 6, 4, 6);
        menu.HandleCreated += (_, _) =>
        {
            try { int round = 2; DwmSetWindowAttribute(menu.Handle, 33, ref round, sizeof(int)); } catch { }
        };
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Round(new RectangleF(2, 1, e.Item.Width - 4, e.Item.Height - 2), 6);
        using var b = new SolidBrush(Theme.Tint(Theme.Primary, .9f));
        e.Graphics.FillPath(b, path);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = !e.Item.Enabled ? Theme.Muted : e.Item.Selected ? Theme.Primary : Theme.Text;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        Theme.Draw(e.Graphics, Theme.GCheck, Theme.IconsSmall, Theme.Primary, e.ImageRectangle,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private class Colors : ProfessionalColorTable
    {
        public override Color MenuBorder => Theme.Border;
        public override Color ToolStripDropDownBackground => Theme.Card;
        public override Color ImageMarginGradientBegin => Theme.Card;
        public override Color ImageMarginGradientMiddle => Theme.Card;
        public override Color ImageMarginGradientEnd => Theme.Card;
        public override Color SeparatorDark => Theme.Border;
        public override Color SeparatorLight => Theme.Card;
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => Theme.Card;
    }
}

/// <summary>Lista desplegable propia (ancho exacto, resaltado de fila completa, ✓ y nota a la derecha).</summary>
public class PopupList : Control
{
    public record Entry(string Text, string Hint, bool Checked, Action OnPick);

    private const int RowH = 34, Pad = 4;
    private readonly List<Entry> _entries;
    private int _hover = -1;
    public event Action? Picked;

    public PopupList(IEnumerable<Entry> entries, int width)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        _entries = entries.ToList();
        Font = Theme.Body;
        Size = new Size(width, Math.Max(1, _entries.Count) * RowH + Pad * 2);
    }

    private int IndexAt(Point p)
    {
        int i = (p.Y - Pad) / RowH;
        return p.Y >= Pad && i >= 0 && i < _entries.Count ? i : -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int i = IndexAt(e.Location);
        if (i != _hover) { _hover = i; Cursor = i >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        int i = IndexAt(e.Location);
        if (e.Button == MouseButtons.Left && i >= 0)
        {
            Picked?.Invoke();
            _entries[i].OnPick();
        }
        base.OnMouseClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = new Pen(Theme.Border)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);

        if (_entries.Count == 0)
        {
            Theme.Draw(g, L.T("No hay versiones disponibles"), Font, Theme.Muted, new Rectangle(14, Pad, Width - 28, RowH));
            return;
        }
        for (int i = 0; i < _entries.Count; i++)
        {
            var en = _entries[i];
            var row = new Rectangle(Pad, Pad + i * RowH, Width - Pad * 2, RowH);
            bool hover = i == _hover;
            if (hover)
            {
                using var path = Theme.Round(new RectangleF(row.X, row.Y + 1, row.Width, row.Height - 2), 6);
                using var b = new SolidBrush(Theme.Tint(Theme.Primary, .9f));
                g.FillPath(b, path);
            }
            if (en.Checked)
                Theme.Draw(g, Theme.GCheck, Theme.IconsSmall, Theme.Primary, new Rectangle(row.X + 8, row.Y, 16, row.Height),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            int hintW = en.Hint.Length > 0 ? TextRenderer.MeasureText(en.Hint, Theme.Small).Width + 10 : 0;
            Theme.Draw(g, en.Text, en.Checked ? Theme.Semibold : Font, hover || en.Checked ? Theme.Primary : Theme.Text,
                new Rectangle(row.X + 32, row.Y, row.Width - 40 - hintW, row.Height));
            if (hintW > 0)
                Theme.Draw(g, en.Hint, Theme.Small, Theme.Muted, new Rectangle(row.Right - hintW - 4, row.Y, hintW, row.Height),
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>Muestra la lista debajo de <paramref name="anchor"/>, con su mismo ancho.</summary>
    public static void Show(Control anchor, IEnumerable<Entry> entries, Action? closed = null)
    {
        var list = new PopupList(entries, anchor.Width);
        var host = new ToolStripControlHost(list)
        {
            AutoSize = false, Size = list.Size, Margin = Padding.Empty, Padding = Padding.Empty,
        };
        var dd = new ToolStripDropDown { Padding = Padding.Empty, Margin = Padding.Empty, DropShadowEnabled = true };
        dd.Items.Add(host);
        dd.HandleCreated += (_, _) =>
        {
            try { int round = 3; DwmSetWindowAttribute(dd.Handle, 33, ref round, sizeof(int)); } catch { } // esquinas redondeadas pequeñas
        };
        list.Picked += () => dd.Close();
        dd.Closed += (_, _) =>
        {
            closed?.Invoke();
            anchor.BeginInvoke(dd.Dispose);
        };
        dd.Show(anchor, new Point(0, anchor.Height + 4));
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}

/// <summary>Interruptor encendido/apagado independiente.</summary>
public class ToggleSwitch : Control
{
    private bool _hover;
    public event EventHandler? CheckedChanged;

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(46, 26);
        Cursor = Cursors.Hand;
        Margin = new Padding(0);
    }

    public bool Checked
    {
        get;
        set { if (field == value) return; field = value; Invalidate(); CheckedChanged?.Invoke(this, EventArgs.Empty); }
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e) { if (Enabled) Checked = !Checked; base.OnMouseClick(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Prepare(g, this);
        var track = Checked ? Theme.Primary : Theme.Off;
        if (_hover) track = Theme.Mix(track, Color.Black, .08f);
        using (var path = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), (Height - 1) / 2f))
        using (var b = new SolidBrush(track))
            g.FillPath(b, path);
        int knob = Height - 6;
        int x = Checked ? Width - knob - 4 : 3;
        using (var shadow = new SolidBrush(Color.FromArgb(40, 0, 0, 0)))
            g.FillEllipse(shadow, x, 4, knob, knob);
        g.FillEllipse(Brushes.White, x, 3, knob, knob);
    }
}

/// <summary>Campo de texto redondeado; el borde se vuelve azul al escribir.</summary>
public class ModernInput : Control
{
    public TextBox Box { get; } = new() { BorderStyle = BorderStyle.None, Font = Theme.Body, BackColor = Theme.Card, ForeColor = Theme.Text };
    public bool Numeric { get; set; }

    public ModernInput(int width)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(width, 36);
        Margin = new Padding(0);
        Cursor = Cursors.IBeam;
        Controls.Add(Box);
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
        Box.KeyPress += (_, e) => { if (Numeric && !char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar)) e.Handled = true; };
        LayoutBox();
    }

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text { get => Box.Text; set => Box.Text = value ?? ""; }

    public int IntValue => int.TryParse(Box.Text, out var v) ? v : 0;

    private void LayoutBox()
    {
        Box.Location = new Point(12, (Height - Box.PreferredHeight) / 2);
        Box.Width = Width - 24;
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutBox(); }
    protected override void OnClick(EventArgs e) { Box.Focus(); base.OnClick(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Prepare(g, this);
        bool focus = Box.Focused;
        using var path = Theme.Round(new RectangleF(0.75f, 0.75f, Width - 2f, Height - 2f), 8);
        using var b = new SolidBrush(Theme.Card);
        using var p = new Pen(focus ? Theme.Primary : Theme.Border, focus ? 1.5f : 1f);
        g.FillPath(b, path);
        g.DrawPath(p, path);
    }
}

/// <summary>Selector desplegable con el estilo del selector de PHP.</summary>
public class ModernSelect : ModernButton
{
    public List<(string Key, string Label)> Options { get; } = [];
    public event EventHandler? SelectionChanged;

    public ModernSelect(int width) : base("", "")
    {
        Trailing = Theme.GChevron;
        FixedWidth = width;
        Width = width;
        Height = 36;
        Margin = new Padding(0);
        Click += (_, _) =>
        {
            Active = true;
            PopupList.Show(this,
                Options.Select(o => new PopupList.Entry(o.Label, "", o.Key == SelectedKey, () => SelectedKey = o.Key)),
                () => Active = false);
        };
    }

    public string? SelectedKey
    {
        get;
        set
        {
            bool changed = field != value;
            field = value;
            SetContent(Options.FirstOrDefault(o => o.Key == value).Label ?? "", "");
            if (changed) SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>Elemento del menú lateral.</summary>
public class NavItem : Control
{
    private bool _hover;
    public string Glyph { get; }

    public NavItem(string text, string glyph)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Text = text;
        Glyph = glyph;
        Size = new Size(176, 40);
        Margin = new Padding(0, 0, 0, 4);
        Cursor = Cursors.Hand;
    }

    public bool Selected { get; set { field = value; Invalidate(); } }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Prepare(g, this);
        if (Selected || _hover)
        {
            using var path = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), 8);
            using var b = new SolidBrush(Selected ? Theme.Tint(Theme.Primary, .9f) : Theme.Border);
            g.FillPath(b, path);
        }
        var color = Selected ? Theme.Primary : Theme.Text;
        Theme.Draw(g, Glyph, Theme.Icons, color, new Rectangle(14, 0, 20, Height));
        Theme.Draw(g, Text, Selected ? Theme.Semibold : Theme.Body, color, new Rectangle(44, 0, Width - 50, Height));
    }
}

public static class WindowStyle
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hWnd, string? app, string? id);

    private static int Rgb(Color c) => c.R | c.G << 8 | c.B << 16;

    /// <summary>Barra de título del color del fondo (Windows 11) y, en el tema oscuro, barras de desplazamiento oscuras.</summary>
    public static void Apply(Form f)
    {
        try
        {
            int dark = Theme.Dark ? 1 : 0;
            DwmSetWindowAttribute(f.Handle, 20, ref dark, sizeof(int));     // modo oscuro (Windows 10 2004+)
            int caption = Rgb(Theme.Bg);
            DwmSetWindowAttribute(f.Handle, 35, ref caption, sizeof(int));  // color de la barra (Windows 11)
            int border = Rgb(Theme.Border);
            DwmSetWindowAttribute(f.Handle, 34, ref border, sizeof(int));
            int text = Rgb(Theme.Text);
            DwmSetWindowAttribute(f.Handle, 36, ref text, sizeof(int));
        }
        catch { }
        if (Theme.Dark)
        {
            DarkScrollbars(f);
        }
    }

    /// <summary>Barras de desplazamiento oscuras para un control y todo lo que contiene (también lo que se agregue después).</summary>
    public static void DarkScrollbars(Control c)
    {
        if (!Theme.Dark) return;
        void Set(Control x)
        {
            try { SetWindowTheme(x.Handle, "DarkMode_Explorer", null); } catch { }
        }
        if (c.IsHandleCreated) Set(c);
        else c.HandleCreated += (_, _) => Set(c);
        foreach (Control child in c.Controls) DarkScrollbars(child);
        c.ControlAdded += (_, e) => { if (e.Control != null) DarkScrollbars(e.Control); };
    }
}
