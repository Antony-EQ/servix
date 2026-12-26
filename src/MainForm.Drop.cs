namespace Servix;

/// <summary>Arrastrar uno o varios .zip a la ventana instala esas versiones (PHP, Apache, MySQL, Node...).</summary>
public partial class MainForm
{
    /// <summary>Activa soltar archivos en la ventana y en todos sus controles (también los que se agreguen después).</summary>
    private void EnableDrop(Control c)
    {
        c.AllowDrop = true;
        c.DragEnter += OnDragEnter;
        c.DragDrop += OnDragDrop;
        c.ControlAdded += (_, e) => { if (e.Control != null) EnableDrop(e.Control); };
        foreach (Control child in c.Controls) EnableDrop(child);
    }

    private static string[] DroppedArchives(DragEventArgs e) =>
        e.Data?.GetData(DataFormats.FileDrop) is string[] files ? files.Where(ZipDrop.IsArchive).ToArray() : [];

    private void OnDragEnter(object? sender, DragEventArgs e) =>
        e.Effect = !_busy && DroppedArchives(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;

    private async void OnDragDrop(object? sender, DragEventArgs e)
    {
        var zips = DroppedArchives(e);
        if (zips.Length == 0 || _busy) return;
        // Un sitio exportado con Servix se importa (en vez de instalarse como programa).
        if (zips.FirstOrDefault(IsExportedSite) is string site) { BeginInvoke(() => ImportSite(site)); return; }
        bool any = false;
        await RunBusy(async () =>
        {
            foreach (var zip in zips)
                if (await ZipDrop.InstallAsync(_cfg, zip, Log) != null) any = true;
        });
        if (any) RefreshCardInfo();
    }

    private static bool IsExportedSite(string zip)
    {
        try
        {
            using var a = System.IO.Compression.ZipFile.OpenRead(zip);
            return a.GetEntry(SiteArchive.ManifestFile) != null;
        }
        catch { return false; }
    }
}
