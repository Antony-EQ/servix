namespace Servix;

/// <summary>
/// Vigilancia de servicios: si uno que estaba encendido se apaga sin que Servix lo haya pedido (se cerró de golpe,
/// lo cerró otro programa...), avisa con una notificación y lo vuelve a encender. Si se cae 3 veces en 10 minutos,
/// deja de intentarlo y sugiere revisar su registro.
/// </summary>
public partial class MainForm
{
    private const int MaxRestarts = 3;
    private static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DownGrace = TimeSpan.FromSeconds(3); // para no confundir un reinicio con una caída

    private readonly Dictionary<Service, bool> _seenRunning = [];
    private readonly Dictionary<Service, DateTime> _downSince = [];
    private readonly Dictionary<Service, List<DateTime>> _restarts = [];
    private bool _watchWasBusy = true; // al abrir se toma el estado actual como punto de partida
    private Action? _balloonAction;

    /// <summary>Se llama con cada actualización del estado (cada 2 s).</summary>
    private void WatchServices()
    {
        if (_exiting) return;
        if (_busy) { _watchWasBusy = true; return; }
        if (_watchWasBusy)
        {
            // Servix acaba de encender o apagar algo: lo que se ve ahora es lo que el usuario quiere.
            _watchWasBusy = false;
            foreach (var s in _services) _seenRunning[s] = s.IsRunning;
            _downSince.Clear();
            return;
        }

        foreach (var s in _services)
        {
            if (s.IsRunning) { _seenRunning[s] = true; _downSince.Remove(s); continue; }
            if (!_seenRunning.GetValueOrDefault(s)) continue;
            if (!_downSince.TryGetValue(s, out var since)) { _downSince[s] = DateTime.Now; continue; }
            if (DateTime.Now - since < DownGrace) continue;

            _seenRunning[s] = false;
            _downSince.Remove(s);
            OnServiceDied(s);
            return; // uno por vez (el reinicio usa RunBusy)
        }
    }

    private void OnServiceDied(Service s)
    {
        var log = ServiceLog(s);
        Log(L.T($"⚠ {s.Name} se cerró inesperadamente."));

        if (!_cfg.WatchServices)
        {
            Notify(L.T($"{s.Name} se detuvo"), L.T("Se cerró inesperadamente. Haz clic para ver su registro."), log);
            return;
        }

        var times = _restarts.TryGetValue(s, out var t) ? t : _restarts[s] = [];
        times.RemoveAll(x => DateTime.Now - x > RestartWindow);
        if (times.Count >= MaxRestarts)
        {
            Log(L.T($"{s.Name} se cerró {MaxRestarts} veces en 10 minutos: no se volverá a encender solo. Revisa su registro."));
            Notify(L.T($"{s.Name} sigue cerrándose"),
                L.T($"Se cerró {MaxRestarts} veces en 10 minutos y ya no se reinicia solo. Haz clic para ver su registro."), log, ToolTipIcon.Error);
            return;
        }
        times.Add(DateTime.Now);

        Notify(L.T($"{s.Name} se detuvo"), L.T("Se cerró inesperadamente; Servix lo está encendiendo de nuevo."), log);
        _ = RestartDied(s);
    }

    private async Task RestartDied(Service s)
    {
        await RunBusy(() => s.StartAsync(Log), s);
        Log(s.IsRunning ? L.T($"{s.Name} se volvió a encender.") : L.T($"{s.Name} no se pudo volver a encender."));
    }

    /// <summary>Registro de errores de cada servicio (para abrirlo desde la notificación).</summary>
    private static string? ServiceLog(Service s)
    {
        var file = s switch
        {
            ApacheService => "apache_error.log",
            MySqlService => "mysql_error.log",
            NginxService => "nginx_error.log",
            MariaDbService => "mariadb_error.log",
            PostgresService => "postgresql.log",
            MongoService => "mongodb.log",
            _ => null,
        };
        return file == null ? null : Path.GetFullPath(Path.Combine(Paths.Logs, file));
    }

    private void Notify(string title, string text, string? logFile, ToolTipIcon icon = ToolTipIcon.Warning)
    {
        _balloonAction = () => { ShowWindow(); OpenLogs(logFile); };
        try { _tray.ShowBalloonTip(5000, title, text, icon); } catch { /* sin icono */ }
    }

    private void InitWatch()
    {
        _tray.BalloonTipClicked += (_, _) => { var a = _balloonAction; _balloonAction = null; a?.Invoke(); };
        _tray.BalloonTipClosed += (_, _) => _balloonAction = null;
    }
}
