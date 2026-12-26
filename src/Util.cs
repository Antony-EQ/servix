using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Net.NetworkInformation;

namespace Servix;

public static class Net
{
    public static bool IsListening(int port) =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);

    [System.Runtime.InteropServices.DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int tableClass, uint reserved);

    /// <summary>
    /// Procesos que escuchan en un puerto TCP (IPv4 e IPv6), al instante y sin netstat.
    /// Devuelve null si Windows no lo puede decir (entonces solo se sabe que el puerto está ocupado).
    /// </summary>
    public static List<int>? ListenerPids(int port)
    {
        const int TcpTableOwnerPidListener = 3, AfInet = 2, AfInet6 = 23;
        var pids = new List<int>();
        foreach (var (family, rowSize, portOffset, pidOffset) in new[] { (AfInet, 24, 8, 20), (AfInet6, 56, 36, 52) })
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, TcpTableOwnerPidListener, 0);
            if (size <= 0) return null;
            var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buffer, ref size, false, family, TcpTableOwnerPidListener, 0) != 0) return null;
                int count = System.Runtime.InteropServices.Marshal.ReadInt32(buffer);
                for (int i = 0; i < count; i++)
                {
                    var row = buffer + 4 + i * rowSize;
                    // El puerto está en orden de red (big-endian) en los 2 primeros bytes del campo.
                    int p = (System.Runtime.InteropServices.Marshal.ReadByte(row + portOffset) << 8) | System.Runtime.InteropServices.Marshal.ReadByte(row + portOffset + 1);
                    if (p == port) pids.Add(System.Runtime.InteropServices.Marshal.ReadInt32(row + pidOffset));
                }
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
        }
        return pids;
    }

    /// <summary>¿Escucha en el puerto alguno de estos programas? (Si Windows no dice quién, basta con que esté ocupado.)</summary>
    public static bool IsListeningBy(int port, string[] processNames)
    {
        var pids = ListenerPids(port);
        if (pids == null) return IsListening(port);
        foreach (var pid in pids.Distinct())
            try
            {
                using var p = Process.GetProcessById(pid);
                if (processNames.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase)) return true;
            }
            catch { /* el proceso ya terminó */ }
        return false;
    }

    public static async Task<bool> WaitAsync(int port, bool listening, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (IsListening(port) == listening) return true;
            await Task.Delay(250);
        }
        return IsListening(port) == listening;
    }
}

public static class Proc
{
    /// <summary>¿Servix corre como administrador (elevado)? PostgreSQL, por ejemplo, no arranca así sin pg_ctl.</summary>
    public static bool IsElevated()
    {
        using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    /// <summary>Nombre del programa que escucha en un puerto TCP (o null si no se sabe).</summary>
    public static string? PortOwner(int port)
    {
        try
        {
            var (_, output) = Run("netstat.exe", "-ano -p TCP", 10000);
            foreach (var line in output.Split('\n'))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 5 || !parts[0].Equals("TCP", StringComparison.OrdinalIgnoreCase)) continue;
                if (!parts[1].EndsWith(":" + port) || !int.TryParse(parts[^1], out var pid) || pid == 0) continue;
                if (!parts[3].Equals("LISTENING", StringComparison.OrdinalIgnoreCase) && !parts[3].Equals("ESCUCHANDO", StringComparison.OrdinalIgnoreCase)) continue;
                return Process.GetProcessById(pid).ProcessName + ".exe";
            }
        }
        catch { /* sin permiso o el proceso ya terminó */ }
        return null;
    }

    /// <summary>
    /// Inicia un proceso de larga duraciÃ³n (Apache, MySQL...) sin ventana y SIN heredar los canales de Servix.
    /// Process.Start le pasarÃ­a la salida estÃ¡ndar: si "servix start" se usa en un script con la salida redirigida,
    /// el servidor la mantendrÃ­a abierta y el script se quedarÃ­a esperando para siempre.
    /// </summary>
    public static void StartHidden(string exe, string args, IDictionary<string, string>? env = null)
    {
        var vars = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
            .ToDictionary(e => (string)e.Key, e => (string?)e.Value ?? "", StringComparer.OrdinalIgnoreCase);
        if (env != null) foreach (var kv in env) vars[kv.Key] = kv.Value;
        // Bloque de entorno: "NOMBRE=valor\0...\0\0", ordenado como pide Windows.
        var block = string.Concat(vars.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase)
            .Select(v => $"{v.Key}={v.Value}\0")) + "\0";

        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
        var envPtr = Marshal.StringToHGlobalUni(block);
        try
        {
            const uint CREATE_NO_WINDOW = 0x08000000, CREATE_UNICODE_ENVIRONMENT = 0x400;
            if (!CreateProcess(exe, $"\"{exe}\" {args}", IntPtr.Zero, IntPtr.Zero, bInheritHandles: false,
                    CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT, envPtr, Path.GetDirectoryName(exe)!, ref si, out var pi))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), exe);
            CloseHandle(pi.hProcess);
            CloseHandle(pi.hThread);
        }
        finally { Marshal.FreeHGlobal(envPtr); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string? app, string cmdLine, IntPtr procAttr, IntPtr threadAttr,
        bool bInheritHandles, uint flags, IntPtr env, string? cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    /// <summary>Ejecuta un comando corto y devuelve cÃ³digo de salida + salida combinada.</summary>
    public static (int Code, string Output) Run(string exe, string args, int timeoutMs = 30000,
        IDictionary<string, string>? env = null)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        if (env != null)
            foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;

        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(true); } catch { }
            return (-1, L.T("Tiempo de espera agotado"));
        }
        return (p.ExitCode, (stdout.Result + stderr.Result).Trim());
    }

    /// <summary>Termina los procesos con ese nombre cuyo ejecutable estÃ¡ dentro de <paramref name="dir"/>.</summary>
    /// <summary>Cierra los procesos (de ese nombre) que escuchan en alguno de esos puertos. Devuelve cuántos.</summary>
    public static int KillListening(string processName, IReadOnlyCollection<int> ports)
    {
        if (ports.Count == 0) return 0;
        var pids = new HashSet<int>();
        try
        {
            var (_, output) = Run("netstat.exe", "-ano -p TCP", 10000);
            foreach (var line in output.Split('\n'))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 5 || !parts[0].Equals("TCP", StringComparison.OrdinalIgnoreCase)) continue;
                var colon = parts[1].LastIndexOf(':');
                if (colon < 0 || !int.TryParse(parts[1][(colon + 1)..], out var port) || !ports.Contains(port)) continue;
                if (int.TryParse(parts[^1], out var pid) && pid > 0) pids.Add(pid);
            }
        }
        catch { return 0; }
        int n = 0;
        foreach (var pid in pids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (!p.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase)) continue;
                p.Kill(true);
                n++;
            }
            catch { /* ya terminó o sin acceso */ }
        }
        return n;
    }

    public static int KillUnder(string processName, string dir)
    {
        int n = 0;
        foreach (var p in Process.GetProcessesByName(processName))
        {
            try
            {
                var file = p.MainModule?.FileName;
                if (file != null && file.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill(true);
                    n++;
                }
            }
            catch { /* proceso ya terminado o sin acceso */ }
            finally { p.Dispose(); }
        }
        return n;
    }

    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch { /* sin programa asociado */ }
    }
}
