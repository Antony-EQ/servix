using System.Diagnostics;
using System.IO.Compression;

namespace Servix;

/// <summary>
/// Copias de seguridad de MySQL: un .zip por copia en backups\mysql, con un .sql por base de datos.
/// Se hacen solas cada N horas mientras MySQL está encendido y se guardan las últimas M.
/// </summary>
public static class MySqlBackup
{
    private static readonly string[] SystemDbs = ["information_schema", "performance_schema", "mysql", "sys"];
    private static int _running;

    public static string Dir => Path.Combine(Paths.Root, "backups", "mysql");

    public static FileInfo[] List() =>
        Directory.Exists(Dir)
            ? new DirectoryInfo(Dir).GetFiles("*.zip").OrderByDescending(f => f.LastWriteTime).ToArray()
            : [];

    public static bool IsDue(Config c) =>
        c.MySqlBackupEnabled && (List().FirstOrDefault() is not FileInfo last
            || DateTime.Now - last.LastWriteTime >= TimeSpan.FromHours(Math.Max(1, c.MySqlBackupHours)));

    private static string Auth(Config c, MySqlService m) =>
        $"-u root{(string.IsNullOrEmpty(c.MySqlRootPassword) ? "" : $" --password=\"{c.MySqlRootPassword}\"")} -h 127.0.0.1 -P {m.Port}";

    public static List<string> Databases(Config c, MySqlService m)
    {
        var (code, output) = Proc.Run(Path.Combine(m.Dir!, "bin", "mysql.exe"), $"{Auth(c, m)} -N -B -e \"SHOW DATABASES\"");
        if (code != 0) throw new InvalidOperationException(output.Trim());
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(d => !SystemDbs.Contains(d, StringComparer.OrdinalIgnoreCase) && !d.StartsWith("mysql:", StringComparison.Ordinal))
            .ToList();
    }

    /// <summary>Hace una copia ahora. Devuelve la ruta del .zip o null si no se hizo.</summary>
    public static async Task<string?> RunAsync(Config c, MySqlService m, Action<string> log)
    {
        if (m.Dir == null || !m.IsRunning) { log(L.T("Copia de MySQL: MySQL no está en ejecución.")); return null; }
        if (Interlocked.Exchange(ref _running, 1) == 1) return null; // ya hay una copia en curso
        var work = Path.Combine(Paths.Tmp, "backup-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            return await Task.Run(() =>
            {
                var dbs = Databases(c, m);
                if (dbs.Count == 0) { log(L.T("Copia de MySQL: no hay bases de datos que copiar.")); return null; }
                Directory.CreateDirectory(work);
                var dump = Path.Combine(m.Dir, "bin", "mysqldump.exe");
                var failed = new List<string>();
                foreach (var db in dbs)
                {
                    var file = Path.Combine(work, db + ".sql");
                    var (code, output) = Proc.Run(dump,
                        $"{Auth(c, m)} --single-transaction --routines --events --triggers --default-character-set=utf8mb4 " +
                        $"--databases \"{db}\" --result-file=\"{file}\"", timeoutMs: 30 * 60 * 1000);
                    if (code != 0) { failed.Add(db); log(L.T($"Copia de MySQL: error en '{db}': {output.Trim()}")); }
                }

                Directory.CreateDirectory(Dir);
                var zip = Path.Combine(Dir, DateTime.Now.ToString("yyyy-MM-dd_HH-mm") + ".zip");
                if (File.Exists(zip)) File.Delete(zip);
                ZipFile.CreateFromDirectory(work, zip, CompressionLevel.Optimal, includeBaseDirectory: false);
                Prune(c.MySqlBackupKeep);
                var size = new FileInfo(zip).Length / 1048576.0;
                log(L.T($"Copia de MySQL guardada: {Path.GetFileName(zip)} ({dbs.Count - failed.Count} bases de datos, {size:0.0} MB)."));
                return zip;
            });
        }
        catch (Exception ex)
        {
            log(L.T($"Copia de MySQL: no se pudo completar: {ex.Message}"));
            return null;
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { /* temporal */ }
            Interlocked.Exchange(ref _running, 0);
        }
    }

    /// <summary>Borra las copias más antiguas y deja solo las últimas "keep".</summary>
    public static void Prune(int keep)
    {
        foreach (var old in List().Skip(Math.Max(1, keep)))
            try { old.Delete(); } catch { /* en uso: se intentará la próxima vez */ }
    }

    /// <summary>Nombres de las bases de datos guardadas en una copia.</summary>
    public static string[] Contents(string zip)
    {
        using var a = ZipFile.OpenRead(zip);
        return a.Entries.Where(e => e.Name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .Select(e => Path.GetFileNameWithoutExtension(e.Name)).ToArray();
    }

    /// <summary>Restaura todas las bases de datos de una copia (reemplaza sus tablas).</summary>
    public static async Task<bool> RestoreAsync(Config c, MySqlService m, string zip, Action<string> log)
    {
        if (m.Dir == null || !m.IsRunning) { log(L.T("Copia de MySQL: MySQL no está en ejecución.")); return false; }
        var work = Path.Combine(Paths.Tmp, "restore-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            return await Task.Run(() =>
            {
                ZipFile.ExtractToDirectory(zip, work);
                bool ok = true;
                foreach (var sql in Directory.GetFiles(work, "*.sql"))
                {
                    var db = Path.GetFileNameWithoutExtension(sql);
                    log(L.T($"Restaurando '{db}'..."));
                    var (code, output) = Import(Path.Combine(m.Dir, "bin", "mysql.exe"), Auth(c, m), sql);
                    if (code != 0) { ok = false; log(L.T($"No se pudo restaurar '{db}': {output.Trim()}")); }
                }
                log(ok ? L.T($"Copia {Path.GetFileName(zip)} restaurada.") : L.T("La restauración terminó con errores (revisa arriba)."));
                return ok;
            });
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { /* temporal */ }
        }
    }

    /// <summary>Ejecuta un .sql pasándolo por la entrada estándar de mysql.exe (admite rutas con espacios).</summary>
    private static (int Code, string Output) Import(string mysql, string auth, string sqlFile)
    {
        var psi = new ProcessStartInfo(mysql, $"{auth} --default-character-set=utf8mb4")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true,
        };
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var outp = p.StandardOutput.ReadToEndAsync();
        using (var input = File.OpenRead(sqlFile)) input.CopyTo(p.StandardInput.BaseStream);
        p.StandardInput.Close();
        p.WaitForExit();
        return (p.ExitCode, err.Result + outp.Result);
    }
}
