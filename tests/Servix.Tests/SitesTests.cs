using Servix;
using Xunit;

namespace Servix.Tests;

/// <summary>Carpeta www temporal para cada prueba (se borra al terminar).</summary>
public sealed class TempWww : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "servix-tests-" + Guid.NewGuid().ToString("N")[..8]);
    public Config Config { get; }

    public TempWww()
    {
        Directory.CreateDirectory(Root);
        Config = new Config { WwwRoot = Root, BinRoot = Path.Combine(Root, "_bin"), HostPattern = "{name}.test" };
    }

    public string Folder(string name, params string[] files)
    {
        var dir = Path.Combine(Root, name);
        Directory.CreateDirectory(dir);
        foreach (var f in files)
        {
            var path = Path.Combine(dir, f);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "<?php");
        }
        return dir;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, true); } catch { }
    }
}

public class VirtualHostsTests
{
    [Fact]
    public void Cada_carpeta_es_un_sitio_con_nombre_normalizado()
    {
        using var www = new TempWww();
        www.Folder("Mi Sitio");
        www.Folder("tienda_online");
        www.Folder(".oculta");
        www.Folder("con$raro");

        var sites = VirtualHosts.Scan(www.Config);

        Assert.Equal(["mi-sitio.test", "tienda-online.test"], sites.Select(s => s.Host));
        Assert.Equal("mi-sitio", sites[0].Name);
        Assert.EndsWith("Mi Sitio", sites[0].Folder);
    }

    [Fact]
    public void Laravel_usa_la_carpeta_public()
    {
        using var www = new TempWww();
        var dir = www.Folder("app", "public/index.php", "artisan");

        var site = Assert.Single(VirtualHosts.Scan(www.Config));

        Assert.Equal(Path.Combine(dir, "public"), site.DocumentRoot);
        Assert.Equal(dir, site.Folder);
    }

    [Fact]
    public void El_patron_de_dominio_se_aplica()
    {
        using var www = new TempWww();
        www.Folder("blog");
        www.Config.HostPattern = "{name}.dev.local";

        Assert.Equal("blog.dev.local", Assert.Single(VirtualHosts.Scan(www.Config)).Host);
    }

    [Fact]
    public void Sitios_que_son_solo_un_puerto_aparecen_en_la_lista()
    {
        using var www = new TempWww();
        www.Folder("web");
        www.Folder("front");
        www.Config.ProxySites["front"] = 5173;  // carpeta que redirige
        www.Config.ProxySites["api"] = 3000;    // solo nombre y puerto

        var sites = VirtualHosts.Scan(www.Config);

        Assert.Equal(["api.test", "front.test", "web.test"], sites.Select(s => s.Host));
        Assert.Equal(3000, sites[0].ProxyPort);
        Assert.Equal("", sites[0].Folder);
        Assert.Equal(5173, sites[1].ProxyPort);
        Assert.Equal(0, sites[2].ProxyPort);
    }
}

public class SiteTemplatesTests
{
    private static readonly Site Blog = new("blog.test", @"C:\www\blog", "blog", @"C:\www\blog");

    [Fact]
    public void Las_notas_de_la_plantilla_no_pasan_al_resultado()
    {
        var c = new Config();
        var text = SiteTemplates.Render("# nota\n<VirtualHost *:{{port}}>\n  ServerName {{host}}\n</VirtualHost>\n", c, Blog, null);

        Assert.DoesNotContain("# nota", text);
        Assert.Contains("<VirtualHost *:80>", text);
        Assert.Contains("ServerName blog.test", text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void El_bloque_ssl_solo_aparece_con_ssl(bool ssl)
    {
        var c = new Config { SslEnabled = ssl, ApacheSslPort = 8443 };
        var text = SiteTemplates.Render("A\n{{#ssl}}\nSSL {{ssl_port}}\n{{/ssl}}\nB\n", c, Blog, null);

        Assert.Equal(ssl, text.Contains("SSL 8443"));
        Assert.Contains("A", text);
        Assert.Contains("B", text);
    }

    [Fact]
    public void Las_rutas_usan_barras_normales()
    {
        var text = SiteTemplates.Render("DocumentRoot \"{{root}}\"", new Config(), Blog, null);
        Assert.Equal("DocumentRoot \"C:/www/blog\"", text);
    }
}

public class PhpPoolsTests
{
    [Fact]
    public void El_bloque_de_php_entra_en_cada_virtualhost()
    {
        var conf = "<VirtualHost *:80>\n  ServerName a.test\n</VirtualHost>\n<VirtualHost *:443>\n  ServerName a.test\n</VirtualHost>\n";
        var result = PhpPools.InjectApache(conf, @"C:\bin\php\php-8.2.30-Win32-vs16-x64");

        Assert.Equal(2, result.Split("SetHandler \"proxy:balancer://php-8-2-30/\"").Length - 1);
        // php-cgi necesita la ruta real del archivo (sin el prefijo proxy:fcgi:// de PHP-FPM).
        Assert.Contains("ProxyFCGISetEnvIf", result);
    }

    [Fact]
    public void Un_sitio_que_redirige_no_usa_php_propio()
    {
        using var www = new TempWww();
        var phpDir = Path.Combine(www.Config.BinRoot, "php", "php-8.2.30");
        Directory.CreateDirectory(phpDir);
        File.WriteAllText(Path.Combine(phpDir, "php-cgi.exe"), "");
        www.Config.SitePhp["front"] = "php-8.2.30";

        var normal = new Site("front.test", www.Root, "front", www.Root);
        var proxy = normal with { ProxyPort = 3000 };

        Assert.Equal(phpDir, PhpPools.Chosen(www.Config, normal));
        Assert.Null(PhpPools.Chosen(www.Config, proxy));
        Assert.Null(PhpPools.For(www.Config, normal, phpDir)); // la misma que la de Servix = sin versión propia
    }
}

public class ProxySitesTests
{
    [Theory]
    [InlineData("3000", true)]
    [InlineData("5173", true)]
    [InlineData("0", false)]
    [InlineData("70000", false)]
    [InlineData("abc", false)]
    [InlineData("80", false)]   // el de Apache
    [InlineData("8080", false)] // el de Nginx
    public void Valida_el_puerto(string port, bool ok)
    {
        Assert.Equal(ok, ProxySites.ValidatePort(new Config(), port) == null);
    }

    [Fact]
    public void Apache_redirige_con_websocket_y_sin_esperar_al_reintento()
    {
        var c = new Config { SslEnabled = true };
        var text = ProxySites.Apache(c, new Site("app.test", "", "app", "", 5173));

        Assert.Contains("ProxyPass / http://localhost:5173/ upgrade=websocket retry=0", text);
        Assert.Contains("<VirtualHost *:443>", text);
        Assert.Contains("X-Forwarded-Proto \"https\"", text);
    }

    [Fact]
    public void Nginx_redirige_con_websocket()
    {
        var text = ProxySites.Nginx(new Config(), new Site("app.test", "", "app", "", 3000));

        Assert.Contains("proxy_pass http://localhost:3000;", text);
        Assert.Contains("proxy_set_header Upgrade $http_upgrade;", text);
        Assert.Contains("server_name app.test *.app.test;", text);
    }
}
