using System.Text.RegularExpressions;

namespace Servix;

/// <summary>
/// Plantillas editables para la configuración de cada sitio (etc\templates).
/// Variables: {{host}} {{root}} {{port}} {{ssl_port}} {{cert}} {{key}} (y {{nginx}} en Nginx).
/// Lo que va entre {{#ssl}} y {{/ssl}} solo se usa con SSL activado.
/// Un sitio con su propio archivo en la carpeta de configuraciones propias deja de generarse automáticamente.
/// </summary>
public static class SiteTemplates
{
    public static string Dir => Path.Combine(Paths.Etc, "templates");
    public static string ApacheFile => Path.Combine(Dir, "apache-site.conf");
    public static string NginxFile => Path.Combine(Dir, "nginx-site.conf");

    private static string Header(string server, string custom) => (L.En
        ? """
          # Servix template for every site in www (SERVER). Edit it freely: it's never overwritten.
          # Variables: {{host}} {{root}} {{port}} {{ssl_port}} {{cert}} {{key}}
          # Whatever is between {{#ssl}} and {{/ssl}} is only used when SSL is on.
          # To customize a single site: Menu → SERVER → Customize a site (it goes to CUSTOM).
          # Delete this file (or use "Restore original template") to go back to the default.

          """
        : """
          # Plantilla de Servix para cada sitio de www (SERVER). Edítala libremente: nunca se sobrescribe.
          # Variables: {{host}} {{root}} {{port}} {{ssl_port}} {{cert}} {{key}}
          # Lo que está entre {{#ssl}} y {{/ssl}} solo se usa con SSL activado.
          # Para personalizar un solo sitio: Menú → SERVER → Personalizar un sitio (queda en CUSTOM).
          # Borra este archivo (o usa "Restaurar plantilla original") para volver a la de fábrica.

          """).Replace("SERVER", server).Replace("CUSTOM", custom);

    private const string ApacheDefault = """
        <VirtualHost *:{{port}}>
            DocumentRoot "{{root}}"
            ServerName {{host}}
            ServerAlias *.{{host}}
            <Directory "{{root}}">
                AllowOverride All
                Require all granted
            </Directory>
        </VirtualHost>
        {{#ssl}}
        <VirtualHost *:{{ssl_port}}>
            DocumentRoot "{{root}}"
            ServerName {{host}}
            ServerAlias *.{{host}}
            SSLEngine on
            SSLCertificateFile "{{cert}}"
            SSLCertificateKeyFile "{{key}}"
            <Directory "{{root}}">
                AllowOverride All
                Require all granted
            </Directory>
        </VirtualHost>
        {{/ssl}}

        """;

    private const string NginxDefault = """
        server {
            listen {{port}};
        {{#ssl}}
            listen {{ssl_port}} ssl;
            ssl_certificate "{{cert}}";
            ssl_certificate_key "{{key}}";
        {{/ssl}}
            server_name {{host}} *.{{host}};
            root "{{root}}";
            index index.php index.html index.htm;
            location / {
                try_files $uri $uri/ /index.php?$query_string;
            }
            location ~ \.php$ {
                try_files $uri =404;
                fastcgi_pass php_upstream;
                fastcgi_index index.php;
                fastcgi_param SCRIPT_FILENAME $document_root$fastcgi_script_name;
                include "{{nginx}}/conf/fastcgi_params";
                fastcgi_read_timeout 300;
            }
        }

        """;

    /// <summary>Crea las plantillas si no existen (con el contenido de fábrica).</summary>
    public static void Ensure()
    {
        Directory.CreateDirectory(Dir);
        if (!File.Exists(ApacheFile)) File.WriteAllText(ApacheFile, Header("Apache", @"etc\apache\custom") + ApacheDefault);
        if (!File.Exists(NginxFile)) File.WriteAllText(NginxFile, Header("Nginx", @"etc\nginx\custom") + NginxDefault);
    }

    public static void Restore(bool apache)
    {
        var file = apache ? ApacheFile : NginxFile;
        if (File.Exists(file)) File.Delete(file);
        Ensure();
    }

    public static string Apache(Config c, Site s) =>
        s.ProxyPort > 0 ? ProxySites.Apache(c, s) : Render(Load(ApacheFile, ApacheDefault), c, s, nginxDir: null);
    public static string Nginx(Config c, Site s, string nginxDir) =>
        s.ProxyPort > 0 ? ProxySites.Nginx(c, s) : Render(Load(NginxFile, NginxDefault), c, s, nginxDir);

    private static string Load(string file, string fallback)
    {
        Ensure();
        try { return File.ReadAllText(file); }
        catch (IOException) { return fallback; } // abierta en otro programa
    }

    public static string Render(string template, Config c, Site s, string? nginxDir)
    {
        // Las líneas que empiezan con # en la primera columna son notas de la plantilla: no pasan al resultado.
        var text = Regex.Replace(template, @"^#[^\n]*\n?", "", RegexOptions.Multiline);
        text = Regex.Replace(text, @"\{\{#ssl\}\}\r?\n?(.*?)\{\{/ssl\}\}\r?\n?",
            m => c.SslEnabled ? m.Groups[1].Value : "", RegexOptions.Singleline);
        var vars = new Dictionary<string, string>
        {
            ["host"] = s.Host,
            ["root"] = Paths.Fwd(s.DocumentRoot),
            ["port"] = (nginxDir == null ? c.ApachePort : c.NginxPort).ToString(),
            ["ssl_port"] = (nginxDir == null ? c.ApacheSslPort : c.NginxSslPort).ToString(),
            ["cert"] = Paths.Fwd(Ssl.SiteCert),
            ["key"] = Paths.Fwd(Ssl.SiteKey),
            ["nginx"] = nginxDir == null ? "" : Paths.Fwd(nginxDir),
        };
        foreach (var (k, v) in vars) text = text.Replace("{{" + k + "}}", v);
        return text;
    }

    /// <summary>Archivo propio de un sitio (si existe, el sitio no se genera desde la plantilla).</summary>
    public static string CustomFile(bool apache, string host) =>
        Path.Combine(apache ? Paths.ApacheCustom : NginxService.CustomDir, host + ".conf");

    public static bool IsCustom(bool apache, string host) => File.Exists(CustomFile(apache, host));

    /// <summary>Copia la configuración actual del sitio a la carpeta propia para editarla a mano.</summary>
    public static string Customize(Config c, Site s, bool apache, string? nginxDir)
    {
        var file = CustomFile(apache, s.Host);
        if (File.Exists(file)) return file;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var note = L.En
            ? $"# Custom config for {s.Host}. Servix no longer generates this site: edit it freely.\n# Delete this file to go back to the template.\n"
            : $"# Configuración propia de {s.Host}. Servix ya no genera este sitio: edítalo libremente.\n# Borra este archivo para volver a usar la plantilla.\n";
        var body = apache ? Apache(c, s) : Nginx(c, s, nginxDir ?? "");
        File.WriteAllText(file, note + Regex.Replace(body, @"^#.*\r?\n", "", RegexOptions.Multiline).TrimStart());
        return file;
    }
}
