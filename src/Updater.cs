using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Servix;

/// <summary>
/// Actualizaciones: consulta la última versión publicada en GitHub, descarga su instalador (comprobando el SHA-256 que
/// publica GitHub) y lo ejecuta con --update. El instalador reemplaza app\Servix.exe y vuelve a abrir Servix;
/// los servicios siguen funcionando durante la actualización.
/// </summary>
public static class Updater
{
    public const string Repo = "Antony-EQ/servix";
    public const string ReleasesPage = $"https://github.com/{Repo}/releases/latest";

    public sealed record Release(Version Version, string Notes, string Url, string? Sha256, long Size);

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var h = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromMinutes(15),
        };
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"Servix/{L.Version}");
        h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return h;
    }

    public static Version Current => Parse(L.Version) ?? new Version(0, 0);

    internal static Version? Parse(string? s)
    {
        var m = Regex.Match(s ?? "", @"(\d+)\.(\d+)(?:\.(\d+))?");
        if (!m.Success) return null;
        return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
            m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
    }

    /// <summary>La última versión publicada si es más nueva que esta; null si no hay (o no hay internet).</summary>
    public static async Task<Release?> CheckAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var resp = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", cts.Token);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.GetBoolean()) return null;
        var version = Parse(root.GetProperty("tag_name").GetString());
        if (version == null || version <= Current) return null;

        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            if (!name.StartsWith("Servix-Setup", StringComparison.OrdinalIgnoreCase) ||
                !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            string? sha = null;
            if (a.TryGetProperty("digest", out var dg) && dg.GetString() is string digest &&
                digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                sha = digest[7..];
            var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            return new Release(version, notes, a.GetProperty("browser_download_url").GetString()!, sha,
                a.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0);
        }
        return null;
    }

    /// <summary>Notas de la versión en texto simple (sin Markdown) y recortadas para un mensaje.</summary>
    public static string PlainNotes(string md, int max = 700)
    {
        // Si las notas traen una parte "English:" separada por ---, se muestra la del idioma de la interfaz.
        var parts = md.Split("\n---", 2);
        if (parts.Length == 2) md = L.En ? parts[1] : parts[0];
        var text = Regex.Replace(md, @"\*\*|__|`|^#+\s*", "", RegexOptions.Multiline);
        text = Regex.Replace(text, @"\r", "");
        text = Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
        return text.Length > max ? text[..max].TrimEnd() + "…" : text;
    }

    /// <summary>Descarga el instalador a %TEMP% y comprueba su SHA-256. Devuelve la ruta del archivo.</summary>
    public static async Task<string> DownloadAsync(Release r, Action<int> progress)
    {
        var dir = Path.Combine(Path.GetTempPath(), "servix-update");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"Servix-Setup-{r.Version}.exe");
        var part = file + ".part";

        using (var resp = await Http.GetAsync(r.Url, HttpCompletionOption.ResponseHeadersRead))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? r.Size;
            await using var src = await resp.Content.ReadAsStreamAsync();
            await using var dst = File.Create(part);
            var buf = new byte[81920];
            long done = 0;
            int last = -1, n;
            while ((n = await src.ReadAsync(buf)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n));
                done += n;
                if (total > 0 && (int)(done * 100 / total) is var pct && pct != last) { last = pct; progress(pct); }
            }
        }

        if (r.Sha256 != null)
        {
            string actual;
            await using (var fs = File.OpenRead(part)) actual = Convert.ToHexString(await SHA256.HashDataAsync(fs));
            if (!actual.Equals(r.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(part);
                throw new InvalidDataException(L.T("El archivo descargado no coincide con el publicado (SHA-256). No se instaló."));
            }
        }
        File.Move(part, file, overwrite: true);
        return file;
    }

    /// <summary>Lanza el instalador descargado; quien llama debe cerrar Servix enseguida (sin apagar los servicios).</summary>
    public static void Launch(string setup) =>
        Process.Start(new ProcessStartInfo(setup)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(setup)!,
            ArgumentList = { "--update", Paths.Root, "--pid", Environment.ProcessId.ToString() },
        });

    /// <summary>
    /// Modo del instalador: Servix-Setup.exe --update &lt;carpeta&gt; --pid N. Espera a que Servix se cierre, reemplaza
    /// app\Servix.exe (conservando accesos directos e inicio con Windows) y abre la versión nueva.
    /// </summary>
    public static int RunUpdate(string folder, int pid)
    {
        try { using var old = Process.GetProcessById(pid); old.WaitForExit(20_000); }
        catch { /* ya se cerró */ }

        var exe = Path.Combine(folder, "app", "Servix.exe");
        int code = 0;
        try
        {
            // La entrada de "Aplicaciones" de Windows solo se actualiza si es de esta misma carpeta.
            var registered = string.Equals(Installer.InstalledFolder()?.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            Installer.InstallAsync(new Installer.Options(folder, false, false, false, false, false, registered), _ => { })
                .GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            code = 1;
            try
            {
                Directory.CreateDirectory(Path.Combine(folder, "logs"));
                File.WriteAllText(Path.Combine(folder, "logs", "update-error.txt"), ex.ToString());
            }
            catch { /* sin registro */ }
        }
        // Se abre Servix (la versión nueva, o la anterior si falló) para que el usuario no se quede sin él.
        try { if (File.Exists(exe)) Process.Start(new ProcessStartInfo(exe, "--restart") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! }); }
        catch { /* sin abrir */ }
        return code;
    }
}
