using System.Text.RegularExpressions;

namespace Servix;

/// <summary>Ventana pequeña para pedir un texto (nombre de proyecto, de base de datos...).</summary>
public class PromptForm : Form
{
    private readonly ModernInput _input = new(340);
    private readonly Label _error = new() { AutoSize = true, ForeColor = Theme.Danger, Font = Theme.Small };
    private readonly Func<string, string?>? _validate;
    public string Value => _input.Text.Trim();

    private PromptForm(string title, string message, string initial, Func<string, string?>? validate)
    {
        _validate = validate;
        Text = title;
        Font = Theme.Body;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ClientSize = new Size(400, 200);
        Icon = Theme.AppIcon();

        var title_ = new Label { Text = title, AutoSize = true, Font = Theme.Semibold, ForeColor = Theme.Text, Location = new Point(28, 22) };
        var msg = new Label
        {
            Text = message, AutoSize = true, ForeColor = Theme.Muted, MaximumSize = new Size(344, 0), Location = new Point(28, 48),
        };
        // El resto se coloca según la altura del mensaje (puede ocupar varias líneas).
        var extra = Math.Max(0, msg.GetPreferredSize(new Size(344, 0)).Height - 34);
        ClientSize = new Size(400, 200 + extra);
        _input.Location = new Point(28, 92 + extra);
        _input.Text = initial;
        _error.Location = new Point(28, 132 + extra);

        var ok = new ModernButton(L.T("Aceptar"), Theme.GCheck, primary: true) { Height = 36 };
        var cancel = new ModernButton(L.T("Cancelar"), "") { Height = 36 };
        ok.Location = new Point(ClientSize.Width - 28 - ok.Width, 150 + extra);
        cancel.Location = new Point(ok.Left - 8 - cancel.Width, 150 + extra);
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        _input.Box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Accept(); }
            if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
        };
        Controls.AddRange([title_, msg, _input, _error, cancel, ok]);
        Shown += (_, _) => { _input.Box.Focus(); _input.Box.SelectAll(); };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WindowStyle.Apply(this);
    }

    private void Accept()
    {
        var problem = _validate?.Invoke(Value);
        if (problem != null) { _error.Text = "⚠  " + problem; return; }
        DialogResult = DialogResult.OK;
        Close();
    }

    /// <summary>Devuelve el texto escrito, o null si se cancela.</summary>
    public static string? Ask(IWin32Window? owner, string title, string message, string initial = "",
        Func<string, string?>? validate = null)
    {
        using var f = new PromptForm(title, message, initial, validate);
        return f.ShowDialog(owner) == DialogResult.OK ? f.Value : null;
    }

    /// <summary>Validación para nombres de proyecto/base de datos: minúsculas, números y guiones.</summary>
    public static string? ValidName(string v) =>
        string.IsNullOrWhiteSpace(v) ? L.T("Escribe un nombre.")
        : !Regex.IsMatch(v, "^[a-z0-9][a-z0-9_-]{0,62}$") ? L.T("Usa solo minúsculas, números, - y _ (sin espacios).")
        : null;
}
