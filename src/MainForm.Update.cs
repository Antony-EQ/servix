namespace Servix;

/// <summary>Aviso de versiones nuevas (GitHub) y actualización con un clic.</summary>
public partial class MainForm
{
    private FlowLayoutPanel? _headerRight;
    private ModernButton? _updateButton;
    private Updater.Release? _pendingUpdate;
    private DateTime _lastUpdateCheck = DateTime.MinValue;
    private bool _updating;

    /// <summary>Instalado como app\Servix.exe: se puede actualizar solo. Si no (p. ej. ejecutando desde el código), se abre la página.</summary>
    private static bool CanSelfUpdate =>
        string.Equals(Environment.ProcessPath, Path.Combine(Paths.Root, "app", "Servix.exe"), StringComparison.OrdinalIgnoreCase);

    /// <summary>Al abrir: informa si la última actualización falló; luego busca versiones nuevas (en segundo plano).</summary>
    private void InitUpdates()
    {
        var err = Path.Combine(Paths.Logs, "update-error.txt");
        if (File.Exists(err))
        {
            Log(L.T("La última actualización de Servix no se pudo completar (detalles en logs\\update-error.txt)."));
            try { File.Move(err, err + ".old", overwrite: true); } catch { /* en uso */ }
        }
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "servix-update"), true); } catch { /* no existe o en uso */ }

        var t = new System.Windows.Forms.Timer { Interval = 8000 };
        t.Tick += (_, _) => { t.Stop(); t.Dispose(); MaybeCheckUpdates(); };
        t.Start();
    }

    /// <summary>Se llama al abrir y cada minuto (con el temporizador de copias): consulta como mucho una vez al día.</summary>
    private void MaybeCheckUpdates()
    {
        if (!_cfg.CheckUpdates || _pendingUpdate != null || _exiting) return;
        if (DateTime.Now - _lastUpdateCheck < TimeSpan.FromHours(24)) return;
        _lastUpdateCheck = DateTime.Now;
        _ = CheckUpdates(manual: false);
    }

    private async Task CheckUpdates(bool manual)
    {
        Updater.Release? r;
        try { r = await Updater.CheckAsync(); }
        catch (Exception ex)
        {
            if (manual) Log(L.T("No se pudo consultar si hay actualizaciones: ") + ex.Message);
            return;
        }
        if (r == null)
        {
            if (manual) Log(L.T($"Servix está al día (versión {L.Version})."));
            return;
        }
        if (!manual && _cfg.SkippedVersion == r.Version.ToString()) return;
        _pendingUpdate = r;
        ShowUpdateButton(r);
        Log(L.T($"Hay una versión nueva de Servix: {r.Version}. Pulsa “Actualizar” arriba a la derecha."));
        if (manual) OfferUpdate();
    }

    private void ShowUpdateButton(Updater.Release r)
    {
        if (_headerRight == null) return;
        if (_updateButton != null) { _headerRight.Controls.Remove(_updateButton); _updateButton.Dispose(); }
        _updateButton = new ModernButton(L.T($"Actualizar a {r.Version}"), Theme.GDownload, primary: true) { Margin = new Padding(0, 0, 8, 0) };
        _updateButton.Click += (_, _) => OfferUpdate();
        _headerRight.Controls.Add(_updateButton);
        _headerRight.Controls.SetChildIndex(_updateButton, 0);
    }

    private void OfferUpdate()
    {
        if (_pendingUpdate is not { } r || _updating) return;
        ShowWindow();
        var notes = Updater.PlainNotes(r.Notes);
        var text = L.T($"Servix {r.Version} está disponible (tienes la {L.Version}).") + "\n\n" +
                   (notes.Length > 0 ? notes + "\n\n" : "") +
                   (CanSelfUpdate
                       ? L.T("¿Descargar e instalar ahora? Servix se cerrará y se volverá a abrir; tus servicios, proyectos y bases de datos siguen igual.\n\n(No = omitir esta versión)")
                       : L.T("Esta copia de Servix no está instalada con el instalador, así que se abrirá la página de descargas.\n\n(No = omitir esta versión)"));
        var answer = MessageBox.Show(this, text, L.T("Actualizar Servix"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Information);
        if (answer == DialogResult.No)
        {
            _cfg.SkippedVersion = r.Version.ToString();
            _cfg.Save();
            HideUpdateButton();
            Log(L.T($"No se volverá a avisar de la versión {r.Version} (puedes buscarla en el menú → Buscar actualizaciones)."));
            return;
        }
        if (answer != DialogResult.Yes) return;
        if (!CanSelfUpdate) { Proc.Open(Updater.ReleasesPage); return; }
        _ = InstallUpdate(r);
    }

    private void HideUpdateButton()
    {
        _pendingUpdate = null;
        if (_updateButton == null) return;
        _headerRight?.Controls.Remove(_updateButton);
        _updateButton.Dispose();
        _updateButton = null;
    }

    private async Task InstallUpdate(Updater.Release r)
    {
        _updating = true;
        if (_updateButton != null) _updateButton.Enabled = false;
        string setup;
        try
        {
            Log(L.T($"Descargando Servix {r.Version}..."));
            int shown = 0;
            setup = await Task.Run(() => Updater.DownloadAsync(r, pct =>
            {
                if (pct >= shown + 25 && pct < 100) { shown = pct / 25 * 25; Log(L.T($"Descargando... {shown}%")); }
            }));
        }
        catch (Exception ex)
        {
            Log(L.T("No se pudo descargar la actualización: ") + ex.Message);
            _updating = false;
            if (_updateButton != null) _updateButton.Enabled = true;
            return;
        }

        Log(L.T("Instalando la actualización. Servix se volverá a abrir en unos segundos..."));
        try { Updater.Launch(setup); }
        catch (Exception ex)
        {
            Log(L.T("No se pudo iniciar el instalador: ") + ex.Message);
            _updating = false;
            if (_updateButton != null) _updateButton.Enabled = true;
            return;
        }
        // Igual que al cambiar de idioma: se cierra la ventana, los servicios siguen encendidos.
        CloseKeepingServices();
    }
}
