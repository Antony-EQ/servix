namespace Servix;

/// <summary>
/// Sitios que redirigen a un puerto local: miapp.test → localhost:3000 (Node, Vite, Next, Django, Rails...).
/// Puede ser una carpeta de www (el proyecto) o solo un nombre. Apache y Nginx hacen de intermediarios, con SSL
/// y WebSocket (recarga en vivo de Vite/Next). El Host que recibe la aplicación es localhost:puerto, porque los
/// servidores de desarrollo suelen rechazar otros nombres.
/// </summary>
public static class ProxySites
{
    /// <summary>Puerto válido para redirigir (no puede ser uno de los del propio servidor web).</summary>
    public static string? ValidatePort(Config c, string text)
    {
        if (!int.TryParse(text.Trim(), out var port) || port is < 1 or > 65535) return L.T("Escribe un puerto entre 1 y 65535 (p. ej. 3000 o 5173).");
        if (port == c.ApachePort || port == c.ApacheSslPort || port == c.NginxPort || port == c.NginxSslPort)
            return L.T("Ese puerto lo usa el servidor web de Servix: elige el de tu aplicación (p. ej. 3000 o 5173).");
        return null;
    }

    private static string Listen(Config c, bool ssl) => ssl ? $"*:{c.ApacheSslPort}" : $"*:{c.ApachePort}";

    public static string Apache(Config c, Site s)
    {
        var target = $"http://localhost:{s.ProxyPort}/";
        string Block(bool ssl) => $$"""
            <VirtualHost {{Listen(c, ssl)}}>
                ServerName {{s.Host}}
                ServerAlias *.{{s.Host}}
            {{(ssl ? $"    SSLEngine on\n    SSLCertificateFile \"{Paths.Fwd(Ssl.SiteCert)}\"\n    SSLCertificateKeyFile \"{Paths.Fwd(Ssl.SiteKey)}\"\n" : "")}}    # retry=0: en cuanto la aplicación arranca, vuelve a responder (sin esperar 60 s)
                ProxyPass / {{target}} upgrade=websocket retry=0 timeout=300
                ProxyPassReverse / {{target}}
                RequestHeader set X-Forwarded-Proto "{{(ssl ? "https" : "http")}}"
                ErrorDocument 503 "{{L.T($"Servix: no hay ninguna aplicación escuchando en el puerto {s.ProxyPort}. Iníciala (por ejemplo, npm run dev) y recarga.")}}"
            </VirtualHost>

            """;
        return Block(false) + (c.SslEnabled ? Block(true) : "");
    }

    public static string Nginx(Config c, Site s)
    {
        var ssl = c.SslEnabled
            ? $"\n        listen {c.NginxSslPort} ssl;\n        ssl_certificate \"{Paths.Fwd(Ssl.SiteCert)}\";\n        ssl_certificate_key \"{Paths.Fwd(Ssl.SiteKey)}\";"
            : "";
        return $$"""
                server {
                    listen {{c.NginxPort}};{{ssl}}
                    server_name {{s.Host}} *.{{s.Host}};
                    location / {
                        proxy_pass http://localhost:{{s.ProxyPort}};
                        proxy_http_version 1.1;
                        proxy_set_header Upgrade $http_upgrade;
                        proxy_set_header Connection $connection_upgrade;
                        proxy_set_header X-Forwarded-Host $host;
                        proxy_set_header X-Forwarded-Proto $scheme;
                        proxy_read_timeout 300;
                    }
                }

            """;
    }

    /// <summary>Para el bloque http de nginx.conf (Connection: upgrade solo cuando el navegador pide WebSocket).</summary>
    public const string NginxMap = """
            map $http_upgrade $connection_upgrade {
                default upgrade;
                ''      close;
            }
        """;
}
