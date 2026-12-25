using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Servix;

/// <summary>
/// Abrir sitios desde el móvil (u otro equipo de la misma red): cada sitio activado escucha en un puerto propio
/// (http://192.168.x.x:8800) y, como al compartir, se corrigen los enlaces que apuntan al dominio .test.
/// </summary>
public static class Lan
{
    public const int FirstPort = 8800, LastPort = 8899;
    private const string FirewallRule = "Servix LAN";

    /// <summary>IP de esta PC en la red local (la de la conexión con puerta de enlace), o null sin red.</summary>
    public static string? LocalIp()
    {
        var candidates = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(n => (Nic: n, Props: n.GetIPProperties()))
            .SelectMany(x => x.Props.UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(a.Address))
                .Select(a => (x.Nic, a.Address, Gateway: x.Props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))))
            .ToList();
        // Primero la conexión con salida a internet (Wi-Fi o cable); las de máquinas virtuales no tienen puerta de enlace.
        return candidates.OrderByDescending(c => c.Gateway)
            .ThenBy(c => c.Nic.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) || c.Nic.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .Select(c => c.Address.ToString()).FirstOrDefault();
    }

    internal static bool IsPrivate(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
    }

    public static int? Port(Config c, Site s) => c.LanSites.TryGetValue(s.Name, out var p) ? p : null;

    /// <summary>Activa el sitio para la red local; devuelve su puerto (el mismo de siempre si ya tenía uno).</summary>
    public static int Enable(Config c, Site s)
    {
        if (Port(c, s) is int existing) return existing;
        var used = c.LanSites.Values.ToHashSet();
        var port = Enumerable.Range(FirstPort, LastPort - FirstPort + 1).FirstOrDefault(p => !used.Contains(p) && !Net.IsListening(p));
        if (port == 0) throw new InvalidOperationException(L.T("No quedan puertos libres para abrir más sitios en el móvil."));
        c.LanSites[s.Name] = port;
        c.Save();
        return port;
    }

    public static void Disable(Config c, Site s)
    {
        if (c.LanSites.Remove(s.Name)) c.Save();
    }

    public static string? Url(Config c, Site s) => Port(c, s) is int p && LocalIp() is string ip ? $"http://{ip}:{p}/" : null;

    /// <summary>Bloque para httpd.conf con los sitios abiertos en la red local (vacío si no hay ninguno).</summary>
    public static string ApacheConf(Config c, List<Site> sites, Func<string, string?> phpHandler)
    {
        var active = sites.Where(s => Port(c, s) != null).ToList();
        if (active.Count == 0) return "";
        var prepend = Share.EnsurePrependFile();
        var sb = new System.Text.StringBuilder("# ── Sitios abiertos en el móvil (clic derecho en un sitio → Abrir en el móvil) ──\n");
        foreach (var s in active)
        {
            var port = Port(c, s)!.Value;
            var hostRx = System.Text.RegularExpressions.Regex.Escape(s.Host);
            sb.Append($"Listen {port}\n<VirtualHost *:{port}>\n");
            if (s.ProxyPort > 0)
                sb.Append($$"""
                        ProxyPreserveHost Off
                        ProxyPass / http://localhost:{{s.ProxyPort}}/ upgrade=websocket retry=0 timeout=300
                        ProxyPassReverse / http://localhost:{{s.ProxyPort}}/
                    </VirtualHost>

                    """);
            else
            {
                var dir = Paths.Fwd(s.DocumentRoot);
                sb.Append($$"""
                    {{phpHandler(s.Host) ?? ""}}
                        DocumentRoot "{{dir}}"
                        SetEnv SERVIX_LOCAL_HOST {{s.Host}}
                        SetEnv SERVIX_SCHEME http
                        php_value auto_prepend_file "{{prepend}}"
                        Header always edit Location "^https?://{{hostRx}}(:\d+)?$" "/"
                        Header always edit Location "^https?://{{hostRx}}(:\d+)?/" "/"
                        Header always edit* Link "<https?://{{hostRx}}(:\d+)?/" "</"
                        <Directory "{{dir}}">
                            AllowOverride All
                            Require all granted
                        </Directory>
                    </VirtualHost>

                    """);
            }
        }
        return sb.ToString();
    }

    /// <summary>¿Ya existe la regla del firewall de Windows que deja entrar al móvil?</summary>
    public static bool FirewallAllowed()
    {
        try { return Proc.Run("netsh.exe", $"advfirewall firewall show rule name=\"{FirewallRule}\"", 15000).Code == 0; }
        catch { return true; } // si no se puede consultar, no se insiste
    }

    /// <summary>
    /// Crea la regla del firewall (pide permiso de administrador): solo los puertos de Servix para el móvil
    /// y solo para equipos de la misma red local.
    /// </summary>
    public static bool AllowFirewall()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("netsh.exe",
                $"advfirewall firewall add rule name=\"{FirewallRule}\" dir=in action=allow protocol=TCP localport={FirstPort}-{LastPort} remoteip=localsubnet profile=any")
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            })!;
            p.WaitForExit(30000);
            return FirewallAllowed();
        }
        catch { return false; } // el usuario no dio permiso
    }
}
