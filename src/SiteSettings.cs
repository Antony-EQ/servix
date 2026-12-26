using System.Text.RegularExpressions;
using System.IO.Compression;

namespace Servix;

/// <summary>Una tarea programada del sitio, con su carpeta relativa a la del sitio ("" = la raíz).</summary>
public sealed record SiteTaskSetting(string Name, string Command, string Folder, int Minutes, bool Enabled);

/// <summary>
/// Ajustes que el sitio tiene en Servix y que viajan con él al exportarlo: abrirlo en el móvil, sus tareas programadas
/// (incluido el programador de Laravel) y su configuración propia de Apache/Nginx (va como archivo aparte en el .zip).
/// Las rutas originales sirven para adaptar esa configuración a la carpeta y al dominio nuevos.
/// </summary>
public sealed record SiteSettings(
    int? LanPort, List<SiteTaskSetting> Tasks, bool CustomApache, bool CustomNginx,
    string OldFolder, string OldDocumentRoot, string OldServixRoot)
{
    public const string ApacheEntry = "settings/apache.conf";
    public const string NginxEntry = "settings/nginx.conf";

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => LanPort == null && Tasks.Count == 0 && !CustomApache && !CustomNginx;

    // ───────────── Exportar ─────────────

    /// <summary>Ajustes actuales del sitio (null si no tiene ninguno).</summary>
    public static SiteSettings? Capture(Config c, Site site)
    {
        var tasks = site.Folder.Length == 0 ? [] : c.Tasks
            .Where(t => t.Folder.Length > 0 && IsInside(t.Folder, site.Folder))
            .Select(t => new SiteTaskSetting(t.Name, t.Command, Path.GetRelativePath(site.Folder, t.Folder) is "." ? "" : Path.GetRelativePath(site.Folder, t.Folder),
                t.Minutes, t.Enabled))
            .ToList();
        var s = new SiteSettings(Lan.Port(c, site), tasks,
            SiteTemplates.IsCustom(true, site.Host), SiteTemplates.IsCustom(false, site.Host),
            Paths.Fwd(site.Folder), Paths.Fwd(site.DocumentRoot), Paths.Fwd(Paths.Root));
        return s.IsEmpty ? null : s;
    }

    /// <summary>Guarda en el .zip los archivos de configuración propia del sitio.</summary>
    public void WriteFiles(ZipArchive zip, string host)
    {
        if (CustomApache) zip.CreateEntryFromFile(SiteTemplates.CustomFile(true, host), ApacheEntry);
        if (CustomNginx) zip.CreateEntryFromFile(SiteTemplates.CustomFile(false, host), NginxEntry);
    }

    private static bool IsInside(string path, string folder)
    {
        var p = Path.GetFullPath(path).TrimEnd('\\') + "\\";
        var f = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        return p.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }

    // ───────────── Importar ─────────────

    /// <summary>
    /// Configuración propia adaptada a esta PC: el dominio, la carpeta del sitio, su carpeta pública y la de Servix
    /// (certificados, Nginx...) cambian por los nuevos.
    /// </summary>
    internal static string AdaptConf(string text, string oldHost, string newHost, IEnumerable<(string Old, string New)> paths)
    {
        // Todo en una pasada: si la carpeta pública es la del sitio (o una contiene a la otra), cada trozo cambia una
        // sola vez. Las rutas más largas primero; ni las rutas ni el dominio cambian si solo coinciden al principio
        // de otro nombre (www/tienda-2, mitienda.test).
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (o, n) in paths) if (o.Length > 0) map.TryAdd(o, n);
        map.TryAdd(oldHost, newHost);
        var pattern = string.Join("|", map.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape));
        return Regex.Replace(text, $@"(?<![\w-])(?:{pattern})(?![\w-])", m => map[m.Value], RegexOptions.IgnoreCase);
    }

    /// <summary>Puerto para el móvil: el de la otra PC si aquí está libre; si no, el primero libre.</summary>
    internal static int? PickLanPort(int? preferred, ICollection<int> used, Func<int, bool> listening)
    {
        if (preferred is int p && p >= Lan.FirstPort && p <= Lan.LastPort && !used.Contains(p) && !listening(p)) return p;
        foreach (var port in Enumerable.Range(Lan.FirstPort, Lan.LastPort - Lan.FirstPort + 1))
            if (!used.Contains(port) && !listening(port)) return port;
        return null;
    }

    /// <summary>Nombre libre para una tarea (los nombres no se repiten: dan nombre a su registro).</summary>
    internal static string FreeTaskName(string wanted, ICollection<string> used)
    {
        if (!used.Contains(wanted, StringComparer.OrdinalIgnoreCase)) return wanted;
        for (int i = 2; ; i++) if (!used.Contains($"{wanted}-{i}", StringComparer.OrdinalIgnoreCase)) return $"{wanted}-{i}";
    }

    /// <summary>Aplica los ajustes al sitio importado.</summary>
    /// <param name="enableTasks">Las tareas ejecutan comandos: solo se activan si se confirmó.</param>
    public void Apply(Config c, ZipArchive zip, string oldHost, string oldName, Site site, bool enableTasks, Action<string> log)
    {
        // Configuración propia de Apache/Nginx.
        var paths = new List<(string, string)>
        {
            (OldDocumentRoot, Paths.Fwd(site.DocumentRoot)), (OldFolder, Paths.Fwd(site.Folder)), (OldServixRoot, Paths.Fwd(Paths.Root)),
        };
        foreach (var (apache, entry, title) in new[] { (true, ApacheEntry, "Apache"), (false, NginxEntry, "Nginx") })
        {
            if (zip.GetEntry(entry) is not ZipArchiveEntry e) continue;
            using var r = new StreamReader(e.Open());
            var file = SiteTemplates.CustomFile(apache, site.Host);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, AdaptConf(r.ReadToEnd(), oldHost, site.Host, paths));
            log(L.T($"Importar: configuración propia de {title} aplicada (revísala si usaba rutas de la otra PC): {file}"));
        }

        // Abrir en el móvil.
        if (LanPort != null)
        {
            if (PickLanPort(LanPort, c.LanSites.Values.ToHashSet(), Net.IsListening) is int port)
            {
                c.LanSites[site.Name] = port;
                c.Save();
                log(L.T($"Importar: el sitio se abre en el móvil por el puerto {port}.") +
                    (Lan.FirewallAllowed() ? "" : " " + L.T("Usa «Abrir en el móvil» una vez para permitirlo en el cortafuegos de Windows.")));
            }
            else log(L.T("Importar: no quedan puertos libres para abrirlo en el móvil."));
        }

        // Tareas programadas.
        if (Tasks.Count > 0)
        {
            var names = c.Tasks.Select(t => t.Name).ToList();
            foreach (var t in Tasks)
            {
                // El nombre suele llevar el del sitio (laravel-tienda): se cambia por el nuevo.
                var wanted = oldName.Length > 0 ? t.Name.Replace(oldName, site.Name, StringComparison.OrdinalIgnoreCase) : t.Name;
                var name = FreeTaskName(wanted, names);
                names.Add(name);
                c.Tasks.Add(new ScheduledTask
                {
                    Name = name, Command = t.Command, Folder = Path.GetFullPath(Path.Combine(site.Folder, t.Folder)),
                    Minutes = Math.Max(1, t.Minutes), Enabled = enableTasks && t.Enabled,
                });
            }
            c.Save();
            log((enableTasks, Tasks.Count) switch
            {
                (true, 1) => L.T("Importar: tarea programada activada."),
                (true, _) => L.T($"Importar: {Tasks.Count} tareas programadas activadas."),
                (false, 1) => L.T("Importar: tarea programada importada desactivada (actívala en Servix → Tareas programadas)."),
                _ => L.T($"Importar: {Tasks.Count} tareas programadas importadas desactivadas (actívalas en Servix → Tareas programadas)."),
            });
        }
    }
}
