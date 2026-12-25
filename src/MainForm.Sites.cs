using System.Diagnostics;

namespace Servix;

/// <summary>Menú de cada sitio (clic derecho en la lista): abrir, carpeta, editor, terminal, versión de PHP, Xdebug, compartir...</summary>
public partial class MainForm
{
    /// <summary>Sitios en el mismo orden que la lista (cada fila es la dirección del sitio).</summary>
    private List<Site> _siteList = [];

    private string SiteUrl(Site s) => _cfg.SslEnabled
        ? $"https://{s.Host}" + (_cfg.ApacheSslPort == 443 ? "" : ":" + _cfg.ApacheSslPort)
        : $"http://{s.Host}" + (_cfg.ApachePort == 80 ? "" : ":" + _cfg.ApachePort);

    /// <summary>PHP que usa el sitio: el elegido para él o el de todo Servix.</summary>
    private string? SitePhpDir(Site s) => PhpPools.Chosen(_cfg, s) ?? _apache.PhpDir;

    /// <summary>Texto corto bajo el nombre del sitio cuando usa otra versión de PHP ("PHP 8.2.30").</summary>
    private string? SiteBadge(int index)
    {
        if (index < 0 || index >= _siteList.Count) return null;
        var s = _siteList[index];
        if (s.ProxyPort > 0) return "→ :" + s.ProxyPort;
        return PhpPools.For(_cfg, s, _apache.PhpDir) is string d ? "PHP " + Versions.Number(Path.GetFileName(d)) : null;
    }

    private void ShowSiteMenu(int index, Point location)
    {
        if (index < 0 || index >= _siteList.Count) return;
        var site = _siteList[index];
        var menu = NewMenu();
        FillSiteMenu(menu.Items, site);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(_sites, location);
    }

    private void FillSiteMenu(ToolStripItemCollection m, Site site)
    {
        bool idle = !_busy;
        var url = SiteUrl(site);
        var folder = site.Folder.Length > 0 ? site.Folder : site.DocumentRoot;
        m.Add(new ToolStripMenuItem(site.Host) { Enabled = false, Font = new Font(Theme.Body, FontStyle.Bold) });
        m.Add(Sep());
        m.Add(Act(L.T("Abrir en el navegador"), () => Proc.Open(url)));
        m.Add(Act(L.T("Copiar dirección"), () => { try { Clipboard.SetText(url); Log(L.T($"Dirección copiada: {url}")); } catch { } }));
        bool hasFolder = site.Folder.Length > 0;
        if (hasFolder)
        {
            m.Add(Act(L.T("Abrir carpeta"), () => Proc.Open(folder)));
            if (FindVsCode() is string code)
                m.Add(Act(L.T("Abrir en VS Code"), () => OpenInVsCode(code, folder)));
            m.Add(Act(L.T("Terminal aquí"), () => OpenTerminal(folder, PhpPools.Chosen(_cfg, site))));
        }

        m.Add(Sep());
        if (site.ProxyPort > 0)
        {
            // Sitio que redirige a una aplicación (Node, Vite...): no usa PHP.
            m.Add(Act(L.T($"Redirige a localhost:{site.ProxyPort} (cambiar...)"), () => AskProxyPort(site), idle));
            m.Add(Act(L.T($"Abrir localhost:{site.ProxyPort}"), () => Proc.Open($"http://localhost:{site.ProxyPort}")));
            m.Add(Act(hasFolder ? L.T("Dejar de redirigir (volver a servir la carpeta)") : L.T("Quitar este sitio"),
                () => SetProxy(site, 0), idle));
        }
        else
        {
            AddPhpItems(m, site, folder, idle);
            m.Add(Act(L.T("Redirigir a un puerto (Node, Vite...)..."), () => AskProxyPort(site), idle));
        }
        AddShareItems(m, site, idle);
    }

    private void AddPhpItems(ToolStripItemCollection m, Site site, string folder, bool idle)
    {
        var phpDir = SitePhpDir(site);
        m.Add(Sub(L.T($"Versión de PHP ({(phpDir == null ? "—" : Versions.Number(Path.GetFileName(phpDir)))})"), p =>
        {
            var chosen = PhpPools.Chosen(_cfg, site);
            var def = _apache.PhpDir == null ? "" : $" ({Versions.Number(Path.GetFileName(_apache.PhpDir))})";
            p.Add(Act(L.T("La de Servix") + def, () => SetSitePhp(site, null), idle, chosen == null));
            var versions = Versions.List(_cfg.BinRoot, "php", d => File.Exists(Path.Combine(d, "php-cgi.exe")));
            if (versions.Length > 0) p.Add(Sep());
            foreach (var v in versions)
            {
                bool on = chosen != null && Path.GetFileName(chosen).Equals(v, StringComparison.OrdinalIgnoreCase);
                p.Add(Act("PHP " + Versions.Number(v), () => SetSitePhp(site, v), idle, on));
            }
            p.Add(Sep());
            p.Add(Act(L.T("Instalar otra versión (Quick add)..."), () => OpenQuickAdd(), idle));
        }));
        if (phpDir != null)
            m.Add(Sub("Xdebug", x =>
            {
                FillXdebugMenu(x, phpDir, projects: false);
                if (Xdebug.IsInstalled(phpDir)) x.Add(Act(L.T("Preparar VS Code (launch.json)"), () => PrepareVsCode(folder)));
            }));
    }

    private void AddShareItems(ToolStripItemCollection m, Site site, bool idle)
    {
        m.Add(Sep());
        var shared = Share.Get(site.Host);
        m.Add(shared != null
            ? Act(L.T("Dejar de compartir"), () => Share.Stop(site.Host, Log))
            : Act(L.T("Compartir en internet..."), () => ShareSite(site), idle));
        if (shared?.Url is string publicUrl)
            m.Add(Act(L.T("Copiar enlace público"), () => { try { Clipboard.SetText(publicUrl); } catch { } }));
        m.Add(Act(L.T("Personalizar configuración de Apache"), () =>
        {
            bool custom = SiteTemplates.IsCustom(true, site.Host);
            var file = SiteTemplates.Customize(_cfg, site, true, _nginx.Dir);
            if (!custom) Log(L.T($"{site.Host}: ahora usa su propia configuración ({file}). Edítala y pulsa Recargar."));
            OpenFile(file, L.T("La configuración del sitio"));
        }));
    }

    /// <summary>Pide el puerto de la aplicación a la que debe redirigir el sitio.</summary>
    private void AskProxyPort(Site site)
    {
        var port = PromptForm.Ask(this, L.T($"Redirigir {site.Host}"),
            L.T("Puerto de tu aplicación en esta PC (Vite usa 5173, Next y Express 3000, Angular 4200, Django 8000)."),
            site.ProxyPort > 0 ? site.ProxyPort.ToString() : "3000", v => ProxySites.ValidatePort(_cfg, v));
        if (port != null) SetProxy(site, int.Parse(port.Trim()));
    }

    /// <summary>Nuevo sitio que es solo un nombre y un puerto (sin carpeta en www).</summary>
    private void NewProxySite()
    {
        var name = PromptForm.Ask(this, L.T("Nuevo sitio para un puerto"),
            L.T($"Nombre del sitio (quedará como {_cfg.SiteHost("nombre")}):"), "", v =>
            {
                var n = v.Trim().ToLowerInvariant();
                if (!System.Text.RegularExpressions.Regex.IsMatch(n, "^[a-z0-9][a-z0-9-]*$")) return L.T("Usa solo letras, números y guiones.");
                return VirtualHosts.Scan(_cfg).Any(s => s.Name == n) ? L.T("Ya hay un sitio con ese nombre.") : null;
            });
        if (name == null) return;
        var n = name.Trim().ToLowerInvariant();
        AskProxyPort(new Site(_cfg.SiteHost(n), _cfg.WwwRoot, n));
    }

    private void SetProxy(Site site, int port)
    {
        if (port > 0) _cfg.ProxySites[site.Name] = port;
        else if (!_cfg.ProxySites.Remove(site.Name)) return;
        _cfg.Save();
        Log(port > 0
            ? L.T($"{site.Host} redirige a localhost:{port}. Inicia tu aplicación (p. ej. npm run dev) y abre http://{site.Host}")
            : site.Folder.Length > 0 ? L.T($"{site.Host} vuelve a servir su carpeta.") : L.T($"Se quitó {site.Host}."));
        RefreshSites();
        if (_apache.IsRunning || _nginx.IsRunning) _ = RestartWebServers();
        else Log(L.T("Se aplicará al encender Apache o Nginx."));
    }

    private void SetSitePhp(Site site, string? folder)
    {
        if (folder == null || (_apache.PhpDir != null && Path.GetFileName(_apache.PhpDir).Equals(folder, StringComparison.OrdinalIgnoreCase)))
        {
            // Elegir la misma versión que todo Servix equivale a no tener una propia.
            if (!_cfg.SitePhp.Remove(site.Name) && folder == null) return;
            Log(L.T($"{site.Host}: usa el PHP de Servix."));
        }
        else
        {
            _cfg.SitePhp[site.Name] = folder;
            Log(L.T($"{site.Host}: usará PHP {Versions.Number(folder)}."));
        }
        _cfg.Save();
        if (SiteTemplates.IsCustom(true, site.Host))
            Log(L.T($"{site.Host} tiene configuración propia de Apache: allí no se aplica la versión de PHP (bórrala para volver a la plantilla)."));
        _sites.Invalidate();
        if (_apache.IsRunning || _nginx.IsRunning) _ = RestartWebServers();
    }

    private LogViewerForm? _logViewer;

    /// <summary>Abre el visor de registros (una sola ventana); select = archivo a mostrar primero.</summary>
    private void OpenLogs(string? select = null)
    {
        if (_logViewer is { IsDisposed: false })
        {
            if (_logViewer.WindowState == FormWindowState.Minimized) _logViewer.WindowState = FormWindowState.Normal;
            _logViewer.Activate();
            return;
        }
        _logViewer = new LogViewerForm(select);
        _logViewer.Show();
    }

    /// <summary>Ruta de VS Code (code.cmd) si está instalado, o null.</summary>
    private static string? FindVsCode()
    {
        var candidates = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Microsoft VS Code\bin\code.cmd"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft VS Code\bin\code.cmd"),
        };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(Path.Combine(dir.Trim(), "code.cmd"));
        return candidates.FirstOrDefault(File.Exists);
    }

    private void OpenInVsCode(string code, string folder)
    {
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c \"\"{code}\" \"{folder}\"\"")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
            });
        }
        catch (Exception ex) { Log(L.T("No se pudo abrir VS Code: ") + ex.Message); }
    }
}
