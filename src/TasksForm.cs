namespace Servix;

/// <summary>Tareas programadas: lista con su estado, y crear, editar, ejecutar ya, pausar, ver registro y quitar.</summary>
public sealed class TasksForm : Form
{
    private readonly Config _cfg;
    private readonly Func<ScheduledTask, string> _devPath;
    private readonly Action<string> _openLog;
    private readonly ListBox _list = new()
    {
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text,
        Font = Theme.Body, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 58, IntegralHeight = false,
    };
    private readonly Label _empty = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.Muted, BackColor = Theme.Card,
        Text = L.T("No hay tareas. Crea una con \"Nueva tarea\": por ejemplo, el programador de Laravel o una copia diaria."),
    };
    private readonly ModernButton _edit = new(L.T("Editar"), Theme.GEdit);
    private readonly ModernButton _run = new(L.T("Ejecutar ahora"), Theme.GReload);
    private readonly ModernButton _toggle = new(L.T("Pausar"), Theme.GPause);
    private readonly ModernButton _log = new(L.T("Ver registro"), Theme.GLog);
    private readonly ModernButton _remove = new(L.T("Quitar"), Theme.GDelete);
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };

    public TasksForm(Config cfg, Func<ScheduledTask, string> devPath, Action<string> openLog)
    {
        _cfg = cfg;
        _devPath = devPath;
        _openLog = openLog;
        Text = L.T("Tareas programadas");
        Font = Theme.Body;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Icon = Theme.AppIcon();
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(900, 520);
        MinimumSize = new Size(760, 380);
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, Padding = new Padding(16) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        root.Controls.Add(new Label
        {
            AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(2, 0, 0, 10), MaximumSize = new Size(860, 0),
            Text = L.T("Servix ejecuta estos comandos cada cierto tiempo mientras está abierto, con PHP, Composer, Node y Git a mano. La salida de cada tarea queda en su registro."),
        }, 0, 0);

        var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 0, 0, 10) };
        var add = new ModernButton(L.T("Nueva tarea"), char.ConvertFromUtf32(0xE710), primary: true);
        add.Click += (_, _) => Edit(null);
        _edit.Click += (_, _) => { if (Selected is { } t) Edit(t); };
        _run.Click += (_, _) => RunNow();
        _toggle.Click += (_, _) =>
        {
            if (Selected is not { } t) return;
            t.Enabled = !t.Enabled;
            _cfg.Save();
            Refill();
        };
        _log.Click += (_, _) => { if (Selected is { } t) _openLog(Scheduler.LogFile(t.Name)); };
        _remove.Click += (_, _) => Remove();
        bar.Controls.AddRange([add, _edit, _run, _toggle, _log, _remove]);
        root.Controls.Add(bar, 0, 1);

        var card = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(8), Margin = Padding.Empty };
        card.Controls.Add(_list);
        card.Controls.Add(_empty);
        root.Controls.Add(card, 0, 2);
        Controls.Add(root);

        _list.DrawItem += DrawTask;
        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        _list.DoubleClick += (_, _) => { if (Selected is { } t) Edit(t); };
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) Remove(); };
        _timer.Tick += (_, _) => { _list.Invalidate(); UpdateButtons(); };
        _timer.Start();
        FormClosed += (_, _) => { _timer.Stop(); _timer.Dispose(); };
        Refill();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WindowStyle.Apply(this);
    }

    private ScheduledTask? Selected => _list.SelectedIndex >= 0 && _list.SelectedIndex < _cfg.Tasks.Count ? _cfg.Tasks[_list.SelectedIndex] : null;

    private void Refill(ScheduledTask? select = null)
    {
        var keep = select ?? Selected;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var t in _cfg.Tasks) _list.Items.Add(t.Name);
        _list.EndUpdate();
        var i = keep == null ? -1 : _cfg.Tasks.IndexOf(keep);
        if (_cfg.Tasks.Count > 0) _list.SelectedIndex = i >= 0 ? i : 0;
        _empty.Visible = _cfg.Tasks.Count == 0;
        _list.Visible = _cfg.Tasks.Count > 0;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var t = Selected;
        foreach (var b in new[] { _edit, _run, _toggle, _log, _remove }) b.Enabled = t != null;
        if (t == null) return;
        _run.Enabled = !Scheduler.IsRunning(t.Name);
        var text = t.Enabled ? L.T("Pausar") : L.T("Activar");
        if (_toggle.Text != text) _toggle.SetContent(text, t.Enabled ? Theme.GPause : Theme.GCheck);
        _log.Enabled = File.Exists(Scheduler.LogFile(t.Name));
    }

    private void Edit(ScheduledTask? task)
    {
        using var f = new TaskEditForm(_cfg, task);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        if (task == null) _cfg.Tasks.Add(f.Result);
        _cfg.Save();
        Refill(task ?? f.Result);
    }

    private void RunNow()
    {
        if (Selected is not { } t || Scheduler.IsRunning(t.Name)) return;
        var path = _devPath(t);
        _ = Scheduler.RunAsync(_cfg, t, path).ContinueWith(_ => BeginInvoke(() => { _list.Invalidate(); UpdateButtons(); }));
        _list.Invalidate();
        UpdateButtons();
    }

    private void Remove()
    {
        if (Selected is not { } t) return;
        if (MessageBox.Show(this, L.T($"¿Quitar la tarea \"{t.Name}\"?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _cfg.Tasks.Remove(t);
        _cfg.Save();
        Refill();
    }

    private void DrawTask(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _cfg.Tasks.Count) return;
        var t = _cfg.Tasks[e.Index];
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(Theme.Card)) g.FillRectangle(bg, e.Bounds);
        if ((e.State & DrawItemState.Selected) != 0)
        {
            using var path = Theme.Round(new RectangleF(e.Bounds.X + 1, e.Bounds.Y + 2, e.Bounds.Width - 3, e.Bounds.Height - 4), 8);
            using var b = new SolidBrush(Theme.Tint(Theme.Primary, .88f));
            g.FillPath(b, path);
        }

        // Estado a la derecha.
        var last = Scheduler.Last(t.Name);
        var (status, color) = Scheduler.IsRunning(t.Name) ? (L.T("En marcha..."), Theme.Primary)
            : !t.Enabled ? (L.T("Pausada"), Theme.Muted)
            : last is { Code: 0 } ok ? ("✓ " + ok.When.ToString("HH:mm"), Theme.Success)
            : last is { } bad ? ($"⚠ {L.T("error")} {bad.Code} · {bad.When:HH:mm}", Theme.Danger)
            : (L.T("Esperando"), Theme.Muted);
        var statusW = 170;
        var right = new Rectangle(e.Bounds.Right - statusW - 14, e.Bounds.Y, statusW, e.Bounds.Height);
        TextRenderer.DrawText(g, status, Theme.Small, right, color, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);

        var x = e.Bounds.X + 14;
        var w = e.Bounds.Width - statusW - 40;
        var nameColor = t.Enabled ? Theme.Text : Theme.Muted;
        TextRenderer.DrawText(g, t.Name + "   ·   " + Scheduler.Every(t.Minutes), Theme.Semibold,
            new Rectangle(x, e.Bounds.Y + 8, w, 22), nameColor, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        var folder = string.IsNullOrWhiteSpace(t.Folder) ? "www" : t.Folder;
        TextRenderer.DrawText(g, $"{t.Command}    —    {folder}", Theme.Small,
            new Rectangle(x, e.Bounds.Y + 31, w, 20), Theme.Muted, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.PathEllipsis);
    }
}

/// <summary>Crear o editar una tarea: nombre, comando, carpeta y cada cuántos minutos.</summary>
public sealed class TaskEditForm : Form
{
    private readonly Config _cfg;
    private readonly ScheduledTask? _task;
    private readonly ModernInput _name = new(440), _command = new(440), _folder = new(332), _minutes = new(90) { Numeric = true };
    private readonly Label _error = new() { AutoSize = true, ForeColor = Theme.Danger, Font = Theme.Small, Margin = new Padding(0, 4, 0, 0) };
    public ScheduledTask Result { get; private set; } = new();

    public TaskEditForm(Config cfg, ScheduledTask? task)
    {
        _cfg = cfg;
        _task = task;
        Text = task == null ? L.T("Nueva tarea") : L.T("Editar tarea");
        Font = Theme.Body;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Icon = Theme.AppIcon();
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var root = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(28, 22, 28, 20),
        };
        Label Caption(string s) => new() { Text = s, AutoSize = true, Font = Theme.Semibold, ForeColor = Theme.Text, Margin = new Padding(0, 10, 0, 6) };
        Label Hint(string s) => new() { Text = s, AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, MaximumSize = new Size(440, 0), Margin = new Padding(0, 4, 0, 0) };

        root.Controls.Add(Caption(L.T("Nombre")));
        root.Controls.Add(_name);
        root.Controls.Add(Caption(L.T("Comando")));
        root.Controls.Add(_command);
        root.Controls.Add(Hint(L.T("Como en la terminal de Servix. Ej.: php artisan schedule:run · php cron.php · npm run build")));

        root.Controls.Add(Caption(L.T("Carpeta")));
        var folderRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        var browse = new ModernButton(L.T("Elegir..."), Theme.GOpen) { Height = 36, Margin = new Padding(8, 0, 0, 0) };
        browse.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { InitialDirectory = Directory.Exists(_folder.Text) ? _folder.Text : _cfg.WwwRoot };
            if (d.ShowDialog(this) == DialogResult.OK) _folder.Text = d.SelectedPath;
        };
        folderRow.Controls.AddRange([_folder, browse]);
        root.Controls.Add(folderRow);
        root.Controls.Add(Hint(L.T("Vacía = la carpeta www.")));

        root.Controls.Add(Caption(L.T("Cada cuántos minutos")));
        root.Controls.Add(_minutes);
        root.Controls.Add(Hint(L.T("1 = cada minuto · 60 = cada hora · 1440 = cada día")));
        root.Controls.Add(_error);

        var buttons = new FlowLayoutPanel { AutoSize = false, Size = new Size(440, 40), FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new Padding(0, 14, 0, 0) };
        var ok = new ModernButton(L.T("Guardar"), Theme.GCheck, primary: true) { Height = 36, Margin = Padding.Empty };
        var cancel = new ModernButton(L.T("Cancelar"), "") { Height = 36, Margin = new Padding(0, 0, 8, 0) };
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        buttons.Controls.AddRange([ok, cancel]);
        root.Controls.Add(buttons);
        Controls.Add(root);

        _name.Text = task?.Name ?? "";
        _command.Text = task?.Command ?? "";
        _folder.Text = task?.Folder ?? "";
        _minutes.Text = (task?.Minutes ?? 1).ToString();
        foreach (var i in new[] { _name, _command, _folder, _minutes })
            i.Box.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Accept(); }
                if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
            };
        Shown += (_, _) => _name.Box.Focus();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WindowStyle.Apply(this);
    }

    private void Accept()
    {
        var problem = Scheduler.ValidateName(_cfg, _name.Text, _task)
            ?? (string.IsNullOrWhiteSpace(_command.Text) ? L.T("Escribe el comando.") : null)
            ?? (_folder.Text.Trim().Length > 0 && !Directory.Exists(_folder.Text.Trim()) ? L.T("Esa carpeta no existe.") : null)
            ?? (_minutes.IntValue is < 1 or > 525600 ? L.T("Escribe los minutos (1 o más).") : null);
        if (problem != null) { _error.Text = "⚠  " + problem; return; }
        var t = _task ?? new ScheduledTask();
        t.Name = _name.Text.Trim();
        t.Command = _command.Text.Trim();
        t.Folder = _folder.Text.Trim();
        t.Minutes = _minutes.IntValue;
        Result = t;
        DialogResult = DialogResult.OK;
        Close();
    }
}
