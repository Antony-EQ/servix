using System.IO.Compression;

namespace Servix;

/// <summary>
/// Instala una versión desde un .zip arrastrado a la ventana: reconoce el programa por los archivos que trae
/// (php.exe, httpd.exe, mysqld.exe...) y lo coloca en bin\&lt;programa&gt;\&lt;nombre del zip&gt;.
/// </summary>
public static class ZipDrop
{
    private sealed record Kind(string Folder, string Name, string Exe, int MaxDepth, Func<string, string>? Root = null);

    // El orden importa: MariaDB trae también mysqld.exe; se reconoce antes que MySQL.
    private static readonly Kind[] Kinds =
    [
        new("apache", "Apache", "httpd.exe", 3,
            dir => Directory.GetDirectories(dir, "Apache24", SearchOption.AllDirectories).FirstOrDefault() ?? QuickAdd.SingleFolder(dir)),
        new("mariadb", "MariaDB", "mariadbd.exe", 3),
        new("mysql", "MySQL", "mysqld.exe", 3),
        new("postgresql", "PostgreSQL", "postgres.exe", 3),
        new("mongodb", "MongoDB", "mongod.exe", 3),
        new("php", "PHP", "php.exe", 1),
        new("nginx", "Nginx", "nginx.exe", 1),
        new("nodejs", "Node.js", "node.exe", 1),
        new("python", "Python", "python.exe", 2,
            dir => Directory.Exists(Path.Combine(dir, "tools")) ? Path.Combine(dir, "tools") : QuickAdd.SingleFolder(dir)),
        new("go", "Go", "go.exe", 2),
        new("ruby", "Ruby", "ruby.exe", 2),
        new("redis", "Redis", "redis-server.exe", 1),
        new("mailpit", "Mailpit", "mailpit.exe", 1),
        new("memcached", "Memcached", "memcached.exe", 1),
    ];

    public static bool IsArchive(string path) =>
        path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase);

    /// <summary>Qué programa trae el zip (o null si no se reconoce). Solo lee la lista de archivos.</summary>
    private static Kind? Detect(string zip)
    {
        using var archive = ZipFile.OpenRead(zip);
        var names = archive.Entries.Select(e => e.FullName.Replace('\\', '/').TrimEnd('/').ToLowerInvariant()).ToList();
        foreach (var k in Kinds)
            if (names.Any(n => Path.GetFileName(n) == k.Exe && n.Count(c => c == '/') <= k.MaxDepth)) return k;
        return null;
    }

    /// <summary>Instala el zip. Devuelve la carpeta de destino o null si no se instaló.</summary>
    public static async Task<string?> InstallAsync(Config c, string zip, Action<string> log)
    {
        Kind? kind;
        try { kind = Detect(zip); }
        catch (InvalidDataException) { log(L.T($"{Path.GetFileName(zip)}: no es un zip válido.")); return null; }
        if (kind == null)
        {
            log(L.T($"{Path.GetFileName(zip)}: no se reconoce el programa (se buscan php.exe, httpd.exe, mysqld.exe, node.exe...)."));
            return null;
        }

        var folder = Path.GetFileNameWithoutExtension(zip);
        var target = Path.Combine(c.BinRoot, kind.Folder, folder);
        if (Directory.Exists(target))
        {
            log(L.T($"{kind.Name}: ya existe {target}; no se cambió nada."));
            return null;
        }

        log(L.T($"{kind.Name}: instalando {Path.GetFileName(zip)}..."));
        var work = Path.Combine(Paths.Tmp, "drop-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            await Task.Run(() => ZipFile.ExtractToDirectory(zip, work));
            var root = (kind.Root ?? QuickAdd.SingleFolder)(work);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            try { Directory.Move(root, target); }
            catch (IOException) { Paths.CopyDir(root, target); } // otra unidad
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { /* temporal */ }
        }

        if (kind.Folder == "php" && ApacheService.EnsurePhpIni(c, target) is string msg) log(msg);
        log(L.T($"{kind.Name}: versión {Versions.Number(folder)} agregada en {target}. Elígela en su menú o en Preferencias."));
        return target;
    }
}
