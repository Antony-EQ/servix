using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Servix;

/// <summary>
/// Agrega o quita las carpetas de Servix del PATH del usuario (HKCU\Environment), sin permisos de administrador.
/// Solo toca las entradas que agregó Servix: el resto del PATH queda igual.
/// </summary>
public static class WinPath
{
    /// <summary>Clave del registro. Las pruebas usan otra para no tocar el PATH real.</summary>
    public static string KeyPath { get; set; } = "Environment";

    private static string Norm(string p) => p.Trim().TrimEnd('\\').ToLowerInvariant();

    public static string[] UserEntries()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        var raw = key?.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
        return raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>
    /// Quita del PATH las entradas <paramref name="remove"/> (las que Servix agregó antes) y pone <paramref name="add"/>
    /// al principio, así tienen prioridad sobre otras instalaciones (por ejemplo, otro PHP).
    /// </summary>
    public static void Apply(IEnumerable<string> add, IEnumerable<string> remove)
    {
        var addList = add.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.TrimEnd('\\')).ToList();
        var drop = remove.Concat(addList).Select(Norm).ToHashSet();
        var rest = UserEntries().Where(e => !drop.Contains(Norm(e)));
        var value = string.Join(';', addList.Concat(rest));

        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
        // REG_EXPAND_SZ para no romper entradas como %USERPROFILE%\...
        key.SetValue("Path", value, RegistryValueKind.ExpandString);
        if (KeyPath == "Environment") Broadcast();
    }

    /// <summary>
    /// Programas que también están en el PATH del sistema: en Windows ese va antes que el del usuario,
    /// así que esas versiones tienen prioridad sobre las de Servix.
    /// </summary>
    public static List<(string Exe, string Dir)> MachineConflicts(IEnumerable<string> servixDirs)
    {
        var result = new List<(string, string)>();
        var machine = (Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine) ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Environment.ExpandEnvironmentVariables).ToList();
        var ours = servixDirs.Select(Norm).ToHashSet();
        foreach (var exe in new[] { "php.exe", "mysql.exe", "composer.bat", "node.exe", "python.exe", "git.exe" })
        {
            bool servixHasIt = servixDirs.Any(d => File.Exists(Path.Combine(d, exe)));
            if (!servixHasIt) continue;
            var other = machine.FirstOrDefault(d => !ours.Contains(Norm(d)) && File.Exists(Path.Combine(d, exe)));
            if (other != null) result.Add((Path.GetFileNameWithoutExtension(exe), other));
        }
        return result;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam,
        uint flags, uint timeout, out UIntPtr result);

    /// <summary>Avisa a Windows que cambió el entorno: las terminales nuevas ya ven el PATH nuevo.</summary>
    private static void Broadcast()
    {
        const uint WM_SETTINGCHANGE = 0x001A, SMTO_ABORTIFHUNG = 0x0002;
        SendMessageTimeout((IntPtr)0xFFFF, WM_SETTINGCHANGE, UIntPtr.Zero, "Environment", SMTO_ABORTIFHUNG, 2000, out _);
    }
}
