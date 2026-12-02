using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Servix;

/// <summary>
/// Atajo global Ctrl + (tecla a la izquierda del 1) para abrir, traer o esconder la terminal de Servix.
/// Se usa la tecla por su posición: en un teclado español es "º", en uno inglés es "`".
/// En editores que usan ese mismo atajo para su terminal (VS Code, JetBrains...), la tecla se les deja pasar.
/// </summary>
public partial class MainForm
{
    private const int HotkeyId = 0x5E7;
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000;
    private bool _hotkeyRegistered;
    private uint _hotkeyVk;

    // Programas que usan Ctrl+` para su propia terminal: se les reenvía la tecla.
    private static readonly HashSet<string> HotkeyPassThrough = new(StringComparer.OrdinalIgnoreCase)
    {
        "Code", "Code - Insiders", "Cursor", "Windsurf", "VSCodium", "devenv",
        "phpstorm64", "webstorm64", "idea64", "pycharm64", "rider64", "goland64", "clion64", "datagrip64",
        "sublime_text", "zed",
    };

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint mapType);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    // INPUT de Windows: tipo + unión (el miembro más grande es MOUSEINPUT). En 64 bits mide 40 bytes.
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint Type; public InputUnion U; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT Mi; [FieldOffset(0)] public KEYBDINPUT Ki; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int Dx, Dy; public uint Data, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort Vk, Scan; public uint Flags, Time; public IntPtr Extra; }

    /// <summary>Registra o quita el atajo según Preferencias. Devuelve false si otro programa ya lo usa.</summary>
    private bool ApplyHotkey()
    {
        if (_hotkeyRegistered) { UnregisterHotKey(Handle, HotkeyId); _hotkeyRegistered = false; }
        if (!_cfg.TerminalHotkey) return true;
        _hotkeyVk = MapVirtualKey(0x29, 1); // 0x29 = la tecla a la izquierda del 1 (MAPVK_VSC_TO_VK)
        if (_hotkeyVk == 0) _hotkeyVk = 0xC0;
        _hotkeyRegistered = RegisterHotKey(Handle, HotkeyId, MOD_CONTROL | MOD_NOREPEAT, _hotkeyVk);
        if (!_hotkeyRegistered) Log(L.T("Atajo de la terminal: otro programa ya usa Ctrl + la tecla a la izquierda del 1."));
        return _hotkeyRegistered;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && m.WParam == HotkeyId) OnTerminalHotkey();
        base.WndProc(ref m);
    }

    private void OnTerminalHotkey()
    {
        var fg = GetForegroundWindow();
        GetWindowThreadProcessId(fg, out var fgPid);
        string fgName = "";
        try { fgName = Process.GetProcessById((int)fgPid).ProcessName; } catch { /* ya cerró */ }

        if (HotkeyPassThrough.Contains(fgName))
        {
            PassKeyThrough();
            return;
        }

        var term = FindTerminalWindow();
        if (term == IntPtr.Zero) { OpenTerminal(); return; }
        if (term == fg && !IsIconic(term)) { ShowWindow(term, 6); return; } // SW_MINIMIZE
        if (IsIconic(term)) ShowWindow(term, 9);                             // SW_RESTORE
        SetForegroundWindow(term);
    }

    /// <summary>Reenvía la tecla al programa activo (sin el atajo registrado un momento, para no atraparla de nuevo).</summary>
    private void PassKeyThrough()
    {
        UnregisterHotKey(Handle, HotkeyId);
        _hotkeyRegistered = false;
        var inputs = new INPUT[2];
        inputs[0].Type = inputs[1].Type = 1; // INPUT_KEYBOARD (Ctrl sigue pulsado físicamente)
        inputs[0].U.Ki = new KEYBDINPUT { Vk = (ushort)_hotkeyVk };
        inputs[1].U.Ki = new KEYBDINPUT { Vk = (ushort)_hotkeyVk, Flags = 0x2 }; // KEYEVENTF_KEYUP
        SendInput(2, inputs, Marshal.SizeOf<INPUT>());
        var t = new System.Windows.Forms.Timer { Interval = 150 };
        t.Tick += (_, _) => { t.Stop(); t.Dispose(); if (!_exiting) ApplyHotkey(); };
        t.Start();
    }

    /// <summary>Ventana de la terminal abierta por Servix: Cmder (ConEmu de bin\cmder) o una ventana titulada "Servix".</summary>
    private IntPtr FindTerminalWindow()
    {
        var own = (uint)Environment.ProcessId;
        var cmderDir = Path.Combine(_cfg.BinRoot, "cmder");

        // Cmder (ConEmu) tiene varias ventanas internas: se usa siempre la principal del proceso.
        foreach (var p in Process.GetProcesses().Where(p => p.ProcessName.StartsWith("ConEmu", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                if ((p.MainModule?.FileName ?? "").StartsWith(cmderDir, StringComparison.OrdinalIgnoreCase)
                    && p.MainWindowHandle != IntPtr.Zero)
                    return p.MainWindowHandle;
            }
            catch { /* proceso sin acceso */ }
        }

        var found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            GetWindowThreadProcessId(h, out var pid);
            if (pid == own) return true;
            var sb = new StringBuilder(256);
            GetWindowText(h, sb, sb.Capacity);
            var title = sb.ToString();
            if (title.Length == 0) return true;
            try
            {
                var p = Process.GetProcessById((int)pid);
                bool isCmder = p.ProcessName.StartsWith("ConEmu", StringComparison.OrdinalIgnoreCase)
                               && (p.MainModule?.FileName ?? "").StartsWith(cmderDir, StringComparison.OrdinalIgnoreCase);
                bool isServixConsole = title.StartsWith("Servix", StringComparison.Ordinal)
                                       && p.ProcessName is "WindowsTerminal" or "cmd" or "conhost" or "OpenConsole";
                if (isCmder || isServixConsole) { found = h; return false; }
            }
            catch { /* proceso sin acceso */ }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
