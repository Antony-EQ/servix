using System.Formats.Tar;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace Servix;

/// <summary>Una plantilla de "Crear proyecto". Source vacío = PHP en blanco.</summary>
public sealed record AppTemplate(string Name, string Source)
{
    public bool IsBlank => string.IsNullOrWhiteSpace(Source);
    public bool IsComposer => Source.TrimStart().StartsWith("composer ", StringComparison.OrdinalIgnoreCase);
    public bool IsUrl => Regex.IsMatch(Source, "^https?://", RegexOptions.IgnoreCase);
}

/// <summary>
/// Plantillas configurables en etc\quickapp.conf (una por línea: Nombre=origen).
/// El origen puede ser una URL de .zip/.tar.gz, un .zip de tu PC o un comando "composer ..." (%s = nombre).
/// </summary>
public static class AppTemplates
{
    public static string ConfFile => Path.Combine(Paths.Etc, "quickapp.conf");

    public sealed record Settings(List<AppTemplate?> Items, bool AutoCreateDatabase, bool Cached);

    /// <summary>Lee el archivo (lo crea si no existe). Un null en Items es una línea separadora.</summary>
    public static Settings Load()
    {
        EnsureFile();
        var items = new List<AppTemplate?>();
        bool autoDb = false, cached = true;
        foreach (var raw in File.ReadAllLines(ConfFile))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
            if (line.StartsWith("---")) { if (items.Count > 0 && items[^1] != null) items.Add(null); continue; }
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (key.Equals("AutoCreateDatabase", StringComparison.OrdinalIgnoreCase)) { autoDb = IsTrue(value); continue; }
            if (key.Equals("Cached", StringComparison.OrdinalIgnoreCase)) { cached = IsTrue(value); continue; }
            items.Add(new AppTemplate(key, value));
        }
        if (items.Count > 0 && items[^1] == null) items.RemoveAt(items.Count - 1);
        return new Settings(items, autoDb, cached);
    }

    private static bool IsTrue(string v) => v is "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("yes", StringComparison.OrdinalIgnoreCase);

    public static void EnsureFile()
    {
        if (File.Exists(ConfFile)) return;
        Directory.CreateDirectory(Paths.Etc);
        var header = L.En
            ? """
              # Templates for "New project" in Servix. One per line:  Name=source
              #   source = a .zip / .tar.gz URL, the path to a .zip on your PC,
              #            or a command starting with "composer" (%s = project name). Empty = blank PHP.
              # A line with --- draws a separator in the menu. Lines starting with # are comments.
              # AutoCreateDatabase=true creates a MySQL database named after the project.
              # Cached=true keeps downloads in tmp\cache so the next project is created instantly.
              """
            : """
              # Plantillas para "Crear proyecto" de Servix. Una por línea:  Nombre=origen
              #   origen = una URL de .zip / .tar.gz, la ruta de un .zip en tu PC,
              #            o un comando que empiece por "composer" (%s = nombre del proyecto). Vacío = PHP en blanco.
              # Una línea con --- dibuja un separador en el menú. Las líneas que empiezan con # son comentarios.
              # AutoCreateDatabase=true crea una base de datos MySQL con el nombre del proyecto.
              # Cached=true guarda las descargas en tmp\cache para que el siguiente proyecto se cree al instante.
              """;
        File.WriteAllText(ConfFile, header + """

            AutoCreateDatabase=false
            Cached=true

            PHP=
            WordPress=https://wordpress.org/latest.zip
            ---
            Laravel=composer create-project laravel/laravel %s
            Symfony=composer create-project symfony/skeleton %s
            CodeIgniter=composer create-project codeigniter4/appstarter %s
            CakePHP=composer create-project --prefer-dist cakephp/app %s
            Drupal=composer create-project drupal/recommended-project %s
            ---
            # Mi plantilla=D:\plantillas\mi-base.zip

            """);
    }

    /// <summary>Descarga o copia el archivo y lo descomprime en www\nombre. Devuelve true si es WordPress.</summary>
    public static async Task<bool> Extract(AppTemplate t, Config c, string name, bool cached, Action<string> log)
    {
        var target = ProjectCreator.DirFor(c, name);
        string archive;
        bool temporary = false;
        if (t.IsUrl)
        {
            var cacheDir = Path.Combine(Paths.Tmp, "cache");
            Directory.CreateDirectory(cacheDir);
            var file = Path.Combine(cacheDir, Regex.Replace(t.Name, @"[^\w.-]", "_") + "-" + Path.GetFileName(new Uri(t.Source).LocalPath));
            if (!cached || !File.Exists(file) || File.GetLastWriteTime(file) < DateTime.Now.AddDays(-7))
            {
                log(L.T($"{t.Name}: descargando {t.Source}..."));
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd($"Servix/{L.Version}");
                var bytes = await http.GetByteArrayAsync(t.Source);
                await File.WriteAllBytesAsync(file, bytes);
            }
            archive = file;
            temporary = !cached;
        }
        else
        {
            archive = Environment.ExpandEnvironmentVariables(t.Source.Trim('"'));
            if (!File.Exists(archive)) throw new FileNotFoundException(L.T($"No existe el archivo de la plantilla: {archive}"));
        }

        log(L.T($"{t.Name}: descomprimiendo..."));
        var work = Path.Combine(Paths.Tmp, "app-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var lower = archive.ToLowerInvariant();
            if (lower.EndsWith(".zip"))
                await Task.Run(() => ZipFile.ExtractToDirectory(archive, work));
            else if (lower.EndsWith(".tar.gz") || lower.EndsWith(".tgz"))
            {
                Directory.CreateDirectory(work);
                await using var fs = File.OpenRead(archive);
                await using var gz = new GZipStream(fs, CompressionMode.Decompress);
                await TarFile.ExtractToDirectoryAsync(gz, work, overwriteFiles: true);
            }
            else if (lower.EndsWith(".tar"))
            {
                Directory.CreateDirectory(work);
                await TarFile.ExtractToDirectoryAsync(archive, work, overwriteFiles: true);
            }
            else throw new NotSupportedException(L.T("Formato no admitido: usa .zip, .tar.gz o .tar."));

            var root = QuickAdd.SingleFolder(work);
            try { Directory.Move(root, target); }
            catch (IOException) { Paths.CopyDir(root, target); } // www en otro disco
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { /* temporal */ }
            if (temporary) try { File.Delete(archive); } catch { /* temporal */ }
        }
        return File.Exists(Path.Combine(target, "wp-config-sample.php"));
    }
}
