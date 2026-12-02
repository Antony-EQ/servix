using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Servix;

/// <summary>Un proceso propio definido en etc\Procfile.</summary>
public sealed record ProcDef(string Name, string Command, bool AutoRun, string? Cwd, string? EnvFile, Dictionary<string, string> Env)
{
    public string Slug => Regex.Replace(Name.ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
    public string LogFile => Path.Combine(Paths.Logs, $"proc-{Slug}.log");
}

/// <summary>
/// Procesos propios (Procfile): "Nombre: comando [autorun] [cwd=ruta] [env_file=ruta] [VAR=valor]".
/// Se ejecutan sin ventana, con el PATH de las herramientas de Servix, y su salida va a logs\proc-*.log.
/// </summary>
public static class Procfile
{
    public static string File => Path.Combine(Paths.Etc, "Procfile");
    private static readonly Dictionary<string, Process> Running = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Stopping = new(StringComparer.OrdinalIgnoreCase);

    public static void EnsureFile()
    {
        if (System.IO.File.Exists(File)) return;
        Directory.CreateDirectory(Paths.Etc);
        System.IO.File.WriteAllText(File, L.En
            ? """
              # Your own processes for Servix. One per line:  Name: command
              # Options at the end of the line (all optional):
              #   autorun          starts automatically when Servix opens
              #   cwd=folder       where it runs (relative paths start at the Servix folder; default: www)
              #   env_file=file    loads variables from a .env file
              #   VAR=value        extra environment variable
              # Use quotes for paths with spaces: cwd="D:\My projects\app"
              # They run with the same PATH as the Servix terminal (php, node, composer, python...).
              # Output goes to logs\proc-<name>.log.   Examples (remove the # to use them):
              # Vite: npm run dev cwd=www\myapp
              # Laravel queue: php artisan queue:work cwd=www\myapp autorun
              # Scheduler: php artisan schedule:work cwd=www\myapp

              """
            : """
              # Procesos propios de Servix. Uno por línea:  Nombre: comando
              # Opciones al final de la línea (todas opcionales):
              #   autorun          se enciende solo al abrir Servix
              #   cwd=carpeta      dónde se ejecuta (las rutas relativas parten de la carpeta de Servix; por defecto: www)
              #   env_file=archivo carga variables de un archivo .env
              #   VAR=valor        variable de entorno extra
              # Usa comillas si la ruta tiene espacios: cwd="D:\Mis proyectos\app"
              # Se ejecutan con el mismo PATH que la terminal de Servix (php, node, composer, python...).
              # Lo que imprimen va a logs\proc-<nombre>.log.   Ejemplos (quita el # para usarlos):
              # Vite: npm run dev cwd=www\miapp
              # Cola Laravel: php artisan queue:work cwd=www\miapp autorun
              # Tareas programadas: php artisan schedule:work cwd=www\miapp

              """);
    }

    /// <summary>Lee el Procfile. Las líneas con errores se informan por log y se saltan.</summary>
    public static List<ProcDef> Load(Action<string>? log = null)
    {
        EnsureFile();
        var result = new List<ProcDef>();
        foreach (var raw in System.IO.File.ReadAllLines(File))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
            var colon = line.IndexOf(':');
            // "C:\..." no es un nombre: el nombre no puede ser una sola letra seguida de \.
            if (colon <= 0 || (colon == 1 && line.Length > 2 && line[2] == '\\'))
            {
                log?.Invoke(L.T($"Procfile: línea sin \"Nombre:\" → {line}"));
                continue;
            }
            var name = line[..colon].Trim();
            var rest = line[(colon + 1)..];
            var tokens = Tokenize(rest);
            bool autorun = false;
            string? cwd = null, envFile = null;
            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // Las opciones se leen desde el final mientras parezcan opciones.
            while (tokens.Count > 0)
            {
                var t = tokens[^1].Value;
                var m = Regex.Match(t, @"^([A-Za-z_][A-Za-z0-9_]*)=(.*)$");
                if (t.Equals("autorun", StringComparison.OrdinalIgnoreCase)) autorun = true;
                else if (m.Success && m.Groups[1].Value.Equals("cwd", StringComparison.OrdinalIgnoreCase)) cwd = m.Groups[2].Value;
                else if (m.Success && m.Groups[1].Value.Equals("pwd", StringComparison.OrdinalIgnoreCase)) cwd = m.Groups[2].Value;
                else if (m.Success && m.Groups[1].Value.Equals("env_file", StringComparison.OrdinalIgnoreCase)) envFile = m.Groups[2].Value;
                else if (m.Success && m.Groups[1].Value == m.Groups[1].Value.ToUpperInvariant()) env[m.Groups[1].Value] = m.Groups[2].Value;
                else break;
                tokens.RemoveAt(tokens.Count - 1);
            }
            // El comando se copia tal cual (con sus comillas): solo se quitan las opciones del final.
            var command = tokens.Count == 0 ? "" : rest[..(tokens[^1].Start + tokens[^1].Length)].Trim();
            if (command.Length == 0) { log?.Invoke(L.T($"Procfile: '{name}' no tiene comando.")); continue; }
            result.Add(new ProcDef(name, command, autorun, cwd, envFile, env));
        }
        return result;
    }

    /// <summary>Separa por espacios respetando comillas. Value va sin comillas; Start/Length marcan el texto original.</summary>
    private static List<(string Value, int Start, int Length)> Tokenize(string s)
    {
        var list = new List<(string, int, int)>();
        var sb = new StringBuilder();
        bool quoted = false, any = false;
        int start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (!any && !char.IsWhiteSpace(ch)) start = i;
            if (ch == '"') { quoted = !quoted; any = true; continue; }
            if (char.IsWhiteSpace(ch) && !quoted)
            {
                if (any) { list.Add((sb.ToString(), start, i - start)); sb.Clear(); any = false; }
                continue;
            }
            sb.Append(ch);
            any = true;
        }
        if (any) list.Add((sb.ToString(), start, s.Length - start));
        return list;
    }

    private static string Resolve(string path, Config c) =>
        Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(Paths.Root, path));

    public static bool IsRunning(string name) => Running.TryGetValue(name, out var p) && !p.HasExited;

    public static void Start(ProcDef d, Config c, string devPath, Action<string> log)
    {
        if (IsRunning(d.Name)) return;
        var cwd = d.Cwd == null ? c.WwwRoot : Resolve(d.Cwd, c);
        if (!Directory.Exists(cwd)) { log(L.T($"{d.Name}: no existe la carpeta {cwd}.")); return; }

        var psi = new ProcessStartInfo("cmd.exe", $"/d /s /c \"{d.Command}\"")
        {
            WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["PATH"] = devPath + ";" + Environment.GetEnvironmentVariable("PATH");
        if (d.EnvFile != null)
        {
            var envPath = Resolve(d.EnvFile, c);
            if (!System.IO.File.Exists(envPath)) envPath = Path.Combine(cwd, d.EnvFile);
            if (System.IO.File.Exists(envPath))
                foreach (var (k, v) in ReadEnvFile(envPath)) psi.Environment[k] = v;
            else log(L.T($"{d.Name}: no se encontró {d.EnvFile}; se inicia sin esas variables."));
        }
        foreach (var (k, v) in d.Env) psi.Environment[k] = v;

        Directory.CreateDirectory(Paths.Logs);
        var writer = new StreamWriter(d.LogFile, append: true, Encoding.UTF8) { AutoFlush = true };
        writer.WriteLine($"──── {DateTime.Now:yyyy-MM-dd HH:mm:ss}  {d.Command}  ({cwd})");
        var gate = new object();
        void Write(string? line) { if (line != null) lock (gate) { try { writer.WriteLine(line); } catch { /* cerrado */ } } }

        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => Write(e.Data);
        p.ErrorDataReceived += (_, e) => Write(e.Data);
        p.Exited += (_, _) =>
        {
            int code = 0;
            try { code = p.ExitCode; } catch { /* sin código */ }
            lock (gate) { try { writer.WriteLine($"──── {L.T("terminó")} ({code})"); writer.Dispose(); } catch { /* cerrado */ } }
            bool expected;
            lock (Stopping) expected = Stopping.Remove(d.Name);
            if (!expected) log(L.T($"{d.Name} se detuvo (código {code}). Revisa su registro."));
        };
        try
        {
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            Running[d.Name] = p;
            log(L.T($"{d.Name} iniciado: {d.Command}"));
        }
        catch (Exception ex)
        {
            writer.Dispose();
            log(L.T($"{d.Name}: no se pudo iniciar: {ex.Message}"));
        }
    }

    public static void Stop(string name, Action<string>? log = null)
    {
        if (!Running.Remove(name, out var p)) return;
        try
        {
            if (!p.HasExited)
            {
                lock (Stopping) Stopping.Add(name);
                p.Kill(entireProcessTree: true); // npm, node, php... todo lo que haya lanzado
                log?.Invoke(L.T($"{name} detenido."));
            }
        }
        catch { /* ya terminó */ }
    }

    public static void StopAll()
    {
        foreach (var name in Running.Keys.ToList()) Stop(name);
    }

    private static IEnumerable<(string, string)> ReadEnvFile(string path)
    {
        foreach (var raw in System.IO.File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith("export ")) line = line[7..];
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\'')) value = value[1..^1];
            yield return (line[..eq].Trim(), value);
        }
    }
}
