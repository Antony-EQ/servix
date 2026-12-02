using Microsoft.Win32;

namespace Servix;

/// <summary>Arranque con Windows mediante HKCU\...\Run (no requiere administrador).</summary>
public static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Servix";

    private static string Command => $"\"{Environment.ProcessPath}\" --minimized";

    public static void Apply(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                        ?? Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            // Se reescribe siempre por si el programa se movió de carpeta.
            if (key.GetValue(ValueName) as string != Command)
                key.SetValue(ValueName, Command);
        }
        else if (key.GetValue(ValueName) != null)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
