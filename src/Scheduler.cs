using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Servix;

/// <summary>Un comando que Servix ejecuta cada cierto tiempo mientras está abierto.</summary>
public sealed class ScheduledTask
{
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    /// <summary>Carpeta donde se ejecuta (vacía = www).</summary>
    public string Folder { get; set; } = "";
    public int Minutes { get; set; } = 1;
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// Programador de tareas tipo cron: cada minuto mira qué tareas tocan y las ejecuta en segundo plano,
/// con las herramientas de Servix en el PATH. La salida de cada una se guarda en logs\task-nombre.log.
/// </summary>
public static class Scheduler
{
    public const string LaravelCommand = "php artisan schedule:run";
    private const long MaxLog = 1024 * 1024;
    private static readonly TimeSpan MaxRun = TimeSpan.FromHours(1);

    private static readonly Dictionary<string, DateTime> LastRun = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, int> LastCode = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Running = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    public static string LogFile(string name) =>
        Path.Combine(Paths.Logs, "task-" + Regex.Replace(name.ToLowerInvariant(), @"[^a-z0-9-]+", "-").Trim('-') + ".log");

    public static string? ValidateName(Config c, string name, ScheduledTask? editing)
    {
        if (string.IsNullOrWhiteSpace(name)) return L.T("Escribe un nombre.");
        if (c.Tasks.Any(t => t != editing && t.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)))
            return L.T("Ya hay una tarea con ese nombre.");
        return null;
    }

    /// <summary>Tarea del programador de Laravel para un proyecto (si la tiene).</summary>
    public static ScheduledTask? LaravelTask(Config c, string folder) =>
        c.Tasks.FirstOrDefault(t => t.Command == LaravelCommand && SameDir(t.Folder, folder));

    public static bool SameDir(string a, string b) =>
        a.Length > 0 && b.Length > 0 &&
        Path.GetFullPath(a).TrimEnd('\\').Equals(Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    public static bool IsRunning(string name) { lock (Gate) return Running.Contains(name); }

    /// <summary>Última ejecución en esta sesión de Servix: hora y código de salida (0 = bien).</summary>
    public static (DateTime When, int Code)? Last(string name)
    {
        lock (Gate) return LastRun.TryGetValue(name, out var w) && LastCode.TryGetValue(name, out var code) ? (w, code) : null;
    }

    /// <summary>¿Le toca ejecutarse? La primera vez espera un ciclo entero desde que se abre Servix (o se crea la tarea).</summary>
    internal static bool Due(ScheduledTask t, DateTime now, DateTime? last, DateTime started) =>
        t.Enabled && t.Minutes > 0 && now - (last ?? started) >= TimeSpan.FromMinutes(t.Minutes) - TimeSpan.FromSeconds(5);

    /// <summary>Se llama al abrir Servix: desde aquí cuenta el primer ciclo de las tareas que ya existen.</summary>
    public static void Start(Config c)
    {
        var now = DateTime.Now;
        lock (Gate) foreach (var t in c.Tasks) Added[t.Name] = now;
    }
    private static readonly Dictionary<string, DateTime> Added = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Se llama una vez por minuto: ejecuta las tareas que tocan y no están ya en marcha.</summary>
    public static void Tick(Config c, Func<ScheduledTask, string> devPath, Action<string> log)
    {
        var now = DateTime.Now;
        foreach (var t in c.Tasks.ToList())
        {
            DateTime? last;
            DateTime since;
            lock (Gate)
            {
                if (Running.Contains(t.Name)) continue;
                last = LastRun.TryGetValue(t.Name, out var l) ? l : null;
                // Una tarea nueva (o renombrada) espera un ciclo desde que aparece.
                if (!Added.TryGetValue(t.Name, out since)) Added[t.Name] = since = now;
            }
            if (Due(t, now, last, since)) _ = RunAsync(c, t, devPath(t), log);
        }
    }

    /// <summary>Ejecuta la tarea ya. Devuelve el código de salida (-1 si no se pudo o se pasó de tiempo).</summary>
    public static async Task<int> RunAsync(Config c, ScheduledTask t, string devPath, Action<string>? log = null)
    {
        lock (Gate)
        {
            if (!Running.Add(t.Name)) return -1;
            LastRun[t.Name] = DateTime.Now;
        }
        var watch = Stopwatch.StartNew();
        var output = new StringBuilder();
        int code;
        try
        {
            var cwd = string.IsNullOrWhiteSpace(t.Folder) ? c.WwwRoot : t.Folder;
            if (!Directory.Exists(cwd)) throw new DirectoryNotFoundException(L.T($"No existe la carpeta {cwd}"));
            var psi = new ProcessStartInfo("cmd.exe", "/d /s /c \"" + t.Command + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = cwd,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            psi.Environment["PATH"] = devPath + ";" + Environment.GetEnvironmentVariable("PATH");
            using var p = new Process { StartInfo = psi };
            p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            using var cts = new CancellationTokenSource(MaxRun);
            try
            {
                await p.WaitForExitAsync(cts.Token);
                code = p.ExitCode;
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                lock (output) output.AppendLine(L.T("(detenida: tardó más de una hora)"));
                code = -1;
            }
        }
        catch (Exception ex)
        {
            output.AppendLine(ex.Message);
            code = -1;
        }
        lock (Gate)
        {
            Running.Remove(t.Name);
            LastCode[t.Name] = code;
        }
        Append(t.Name, code, watch.Elapsed, output.ToString());
        if (code != 0) log?.Invoke(L.T($"⚠ La tarea \"{t.Name}\" terminó con error ({code}). Mira su registro."));
        return code;
    }

    private static void Append(string name, int code, TimeSpan took, string output)
    {
        try
        {
            Directory.CreateDirectory(Paths.Logs);
            var file = LogFile(name);
            var head = $"=== {DateTime.Now:yyyy-MM-dd HH:mm:ss} · {(code == 0 ? "OK" : L.T("error") + " " + code)} · {took.TotalSeconds:0.0} s ===";
            File.AppendAllText(file, head + Environment.NewLine + output.TrimEnd() + Environment.NewLine + Environment.NewLine);
            var info = new FileInfo(file);
            if (info.Length > MaxLog)
            {
                // Se queda con la segunda mitad (lo más reciente).
                var bytes = File.ReadAllBytes(file);
                File.WriteAllBytes(file, bytes[(bytes.Length / 2)..]);
            }
        }
        catch { }
    }

    /// <summary>Texto corto para la lista: "cada minuto", "cada 15 min", "cada 2 h".</summary>
    public static string Every(int minutes) => minutes switch
    {
        1 => L.T("cada minuto"),
        < 60 => L.T($"cada {minutes} min"),
        _ when minutes % 1440 == 0 => minutes == 1440 ? L.T("cada día") : L.T($"cada {minutes / 1440} días"),
        _ when minutes % 60 == 0 => minutes == 60 ? L.T("cada hora") : L.T($"cada {minutes / 60} h"),
        _ => L.T($"cada {minutes} min"),
    };
}
