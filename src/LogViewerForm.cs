using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Servix;

/// <summary>
/// Visor de registros: errores y accesos de Apache, PHP, MySQL, Nginx... en vivo (se actualiza cada segundo),
/// con filtro, "solo errores", pausa, vaciar y abrir el archivo.
/// </summary>
public sealed class LogViewerForm : Form
{
    private const int MaxLines = 3000;
    private const int TailBytes = 512 * 1024;

    private readonly ListBox _list = new()
    {
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text,
        Font = Theme.Body, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 34, IntegralHeight = false,
    };
    private readonly RichTextBox _text = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Theme.LogBg,
        ForeColor = Theme.LogText, Font = Theme.Mono, WordWrap = false, DetectUrls = false,
        ScrollBars = RichTextBoxScrollBars.Both, HideSelection = false,
    };
    private readonly ModernInput _filter = new(200);
    private readonly ModernButton _errorsOnly = new(L.T("Solo errores"), Theme.GWarn);
    private readonly ModernButton _pause = new(L.T("Pausar"), Theme.GPause);
    private readonly Label _status = new() { AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(8, 10, 0, 0) };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };

    private readonly List<(string Title, string Path)> _sources = [];
    private readonly List<string> _lines = [];
    private string? _path;
    private long _pos;
    private string _partial = "";
    private bool _paused;

    private static readonly Regex ErrorRx = new(@"\b(error|fatal|crit(ical)?|alert|emerg|exception|failed|denied)\b|\[(error|crit|alert|emerg)\]|PHP (Fatal|Parse) error", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WarnRx = new(@"\b(warn(ing)?|deprecated)\b|\[warn\]|:warn\]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public LogViewerForm(string? select = null)
    {
        Text = L.T("Registros");
        Font = Theme.Body;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Icon = Theme.AppIcon();
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1220, 680);
        MinimumSize = new Size(720, 420);
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) Close();
            if (e.Control && e.KeyCode == Keys.F) { _filter.Box.Focus(); e.SuppressKeyPress = true; }
        };

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(16) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var left = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(8), Margin = new Padding(0, 0, 12, 0) };
        left.Controls.Add(_list);
        _list.DrawItem += DrawSource;
        _list.SelectedIndexChanged += (_, _) => { if (_list.SelectedIndex >= 0) Open(_sources[_list.SelectedIndex].Path); };

        var right = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, Margin = Padding.Empty };
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 10) };
        _filter.Box.PlaceholderText = L.T("Filtrar (Ctrl+F)");
        _filter.Margin = new Padding(0, 0, 8, 0);
        _filter.Box.TextChanged += (_, _) => Render();
        _errorsOnly.Click += (_, _) => { _errorsOnly.Active = !_errorsOnly.Active; Render(); };
        _pause.Click += (_, _) =>
        {
            _paused = !_paused;
            _pause.Active = _paused;
            if (!_paused) { ReadNew(); Render(); }
            UpdateStatus();
        };
        var clear = new ModernButton(L.T("Vaciar"), Theme.GDelete);
        clear.Click += (_, _) => ClearFile();
        var copy = new ModernButton(L.T("Copiar"), Theme.GCopy);
        copy.Click += (_, _) => { try { if (_text.TextLength > 0) Clipboard.SetText(_text.SelectedText.Length > 0 ? _text.SelectedText : _text.Text); } catch { } };
        var open = new ModernButton(L.T("Abrir archivo"), Theme.GOpen);
        open.Click += (_, _) => { if (_path != null && File.Exists(_path)) Proc.Open(_path); };
        foreach (var b in new Control[] { _errorsOnly, _pause, clear, copy, open }) b.Margin = new Padding(0, 0, 8, 0);
        bar.Controls.AddRange([_filter, _errorsOnly, _pause, clear, copy, open, _status]);

        var textCard = new CardPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(12, 10, 4, 4), BackColor = Theme.LogBg, BorderColor = Theme.LogBg, Margin = Padding.Empty,
        };
        textCard.Controls.Add(_text);
        right.Controls.Add(bar, 0, 0);
        right.Controls.Add(textCard, 0, 1);

        root.Controls.Add(left, 0, 0);
        root.Controls.Add(right, 1, 0);
        Controls.Add(root);

        LoadSources();
        var index = select == null ? -1 : _sources.FindIndex(s => s.Path.Equals(select, StringComparison.OrdinalIgnoreCase));
        if (_sources.Count > 0) _list.SelectedIndex = index >= 0 ? index : 0;
        else _text.Text = L.T("Todavía no hay registros. Aparecen al encender los servicios.");

        _timer.Tick += (_, _) => Poll();
        _timer.Start();
        FormClosed += (_, _) => { _timer.Stop(); _timer.Dispose(); };
        _text.HandleCreated += (_, _) => { try { SetWindowTheme(_text.Handle, "DarkMode_Explorer", null); } catch { } };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WindowStyle.Apply(this);
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hWnd, string? app, string? id);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    // ───────────── Fuentes ─────────────
    /// <summary>Registros conocidos (con nombre claro) y cualquier otro .log de la carpeta logs.</summary>
    private void LoadSources()
    {
        var known = new (string File, string Title)[]
        {
            ("apache_error.log", L.T("Apache · errores")),
            (Path.Combine("..", "tmp", "php_errors.log"), L.T("PHP · errores")),
            ("mysql_error.log", L.T("MySQL · errores")),
            ("apache_access.log", L.T("Apache · visitas")),
            ("nginx_error.log", L.T("Nginx · errores")),
            ("nginx_access.log", L.T("Nginx · visitas")),
            ("mariadb_error.log", "MariaDB"),
            ("postgresql.log", "PostgreSQL"),
            ("mongodb.log", "MongoDB"),
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, title) in known)
        {
            var path = Path.GetFullPath(Path.Combine(Paths.Logs, file));
            if (!File.Exists(path)) continue;
            _sources.Add((title, path));
            seen.Add(path);
        }
        if (Directory.Exists(Paths.Logs))
            foreach (var f in Directory.GetFiles(Paths.Logs, "*.log").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                if (!seen.Add(Path.GetFullPath(f))) continue;
                var name = Path.GetFileNameWithoutExtension(f);
                _sources.Add((name.StartsWith("proc-") ? L.T("Proceso · ") + name[5..] : name.StartsWith("task-") ? L.T("Tarea · ") + name[5..] : name, f));
            }
        foreach (var s in _sources) _list.Items.Add(s.Title);
    }

    private void DrawSource(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(Theme.Card)) g.FillRectangle(bg, e.Bounds);
        bool selected = (e.State & DrawItemState.Selected) != 0;
        if (selected)
        {
            using var path = Theme.Round(new RectangleF(e.Bounds.X + 1, e.Bounds.Y + 2, e.Bounds.Width - 3, e.Bounds.Height - 4), 8);
            using var b = new SolidBrush(Theme.Tint(Theme.Primary, .88f));
            g.FillPath(b, path);
        }
        var (title, file) = _sources[e.Index];
        long size = 0;
        try { size = new FileInfo(file).Length; } catch { }
        var r = new Rectangle(e.Bounds.X + 10, e.Bounds.Y, e.Bounds.Width - 20, e.Bounds.Height);
        Theme.Draw(g, title, Theme.Body, selected ? Theme.Primary : Theme.Text, r, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        Theme.Draw(g, SizeText(size), Theme.Small, Theme.Muted, r, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
    }

    private static string SizeText(long b) => b switch
    {
        < 1024 => $"{b} B",
        < 1024 * 1024 => $"{b / 1024.0:0} KB",
        _ => $"{b / 1024.0 / 1024.0:0.0} MB",
    };

    // ───────────── Lectura ─────────────
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    private static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private void Open(string path)
    {
        _path = path;
        _lines.Clear();
        _partial = "";
        _pos = 0;
        try
        {
            using var fs = OpenShared(path);
            var start = Math.Max(0, fs.Length - TailBytes);
            fs.Seek(start, SeekOrigin.Begin);
            var text = Read(fs, fs.Length - start);
            _pos = fs.Length;
            if (start > 0) { var nl = text.IndexOf('\n'); text = nl >= 0 ? text[(nl + 1)..] : ""; } // primera línea cortada
            Add(text);
        }
        catch (Exception ex) { _lines.Add(L.T("No se pudo leer el archivo: ") + ex.Message); }
        Render();
    }

    private static string Read(FileStream fs, long count)
    {
        var buf = new byte[count];
        int read = 0, n;
        while (read < count && (n = fs.Read(buf, read, (int)(count - read))) > 0) read += n;
        // Casi todo viene en UTF-8, pero Apache escribe los mensajes de Windows en ANSI ("interrupción").
        try { return StrictUtf8.GetString(buf, 0, read); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(buf, 0, read); }
    }

    private void Add(string text)
    {
        text = _partial + text.Replace("\r", "");
        var parts = text.Split('\n');
        _partial = parts[^1];                       // la última línea puede estar a medias
        _lines.AddRange(parts[..^1]);
        if (_lines.Count > MaxLines) _lines.RemoveRange(0, _lines.Count - MaxLines);
    }

    /// <summary>Lee lo nuevo del archivo. Devuelve las líneas agregadas (o null si se volvió a cargar todo).</summary>
    private List<string>? ReadNew()
    {
        if (_path == null) return [];
        long length;
        try { length = new FileInfo(_path).Length; }
        catch { return []; }
        if (length < _pos) { Open(_path); return null; } // se vació o se reemplazó
        if (length == _pos) return [];
        try
        {
            using var fs = OpenShared(_path);
            var from = Math.Max(_pos, length - TailBytes);
            fs.Seek(from, SeekOrigin.Begin);
            var before = _lines.Count;
            Add(Read(fs, length - from));
            _pos = length;
            return _lines.Count >= before ? _lines.Skip(before).ToList() : null;
        }
        catch { return []; }
    }

    private void Poll()
    {
        _list.Invalidate(); // tamaños
        if (_paused || _path == null) return;
        var added = ReadNew();
        if (added == null) return;               // ya se volvió a dibujar todo
        var visible = added.Where(Shows).ToList();
        if (visible.Count == 0) return;
        if (_lines.Count >= MaxLines && _text.Lines.Length > MaxLines) { Render(); return; }
        Append(visible, scroll: true);
        UpdateStatus();
    }

    private bool Shows(string line)
    {
        if (_errorsOnly.Active && !ErrorRx.IsMatch(line)) return false;
        var f = _filter.Text.Trim();
        return f.Length == 0 || line.Contains(f, StringComparison.OrdinalIgnoreCase);
    }

    // ───────────── Dibujo ─────────────
    private void Render()
    {
        SendMessage(_text.Handle, 0x000B, IntPtr.Zero, IntPtr.Zero); // WM_SETREDRAW off
        _text.Clear();
        Append(_lines.Where(Shows).ToList(), scroll: false);
        SendMessage(_text.Handle, 0x000B, new IntPtr(1), IntPtr.Zero);
        _text.Invalidate();
        _text.SelectionStart = _text.TextLength;
        _text.ScrollToCaret();
        UpdateStatus();
    }

    private void Append(List<string> lines, bool scroll)
    {
        foreach (var line in lines)
        {
            _text.SelectionStart = _text.TextLength;
            _text.SelectionLength = 0;
            _text.SelectionColor = ErrorRx.IsMatch(line) ? Color.FromArgb(248, 113, 113)
                : WarnRx.IsMatch(line) ? Color.FromArgb(251, 191, 36)
                : Theme.LogText;
            _text.AppendText(line + "\n");
        }
        if (scroll && lines.Count > 0) { _text.SelectionStart = _text.TextLength; _text.ScrollToCaret(); }
    }

    private void UpdateStatus()
    {
        var shown = _lines.Count(Shows);
        _status.Text = (_paused ? L.T("En pausa · ") : L.T("En vivo · ")) +
                       (shown == _lines.Count ? L.T($"{shown} líneas") : L.T($"{shown} de {_lines.Count} líneas"));
    }

    private void ClearFile()
    {
        if (_path == null) return;
        if (MessageBox.Show(this, L.T($"¿Vaciar {Path.GetFileName(_path)}? Se borra su contenido."), L.T("Registros"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            using (var fs = new FileStream(_path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                fs.SetLength(0);
            Open(_path);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, L.T("No se pudo vaciar (el programa que lo usa no lo permite; apágalo e inténtalo de nuevo): ") + ex.Message,
                L.T("Registros"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
