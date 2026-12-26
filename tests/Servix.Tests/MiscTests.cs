using Servix;
using Xunit;

namespace Servix.Tests;

public class UpdaterTests
{
    [Theory]
    [InlineData("v0.4.2", "0.4.2")]
    [InlineData("0.5", "0.5.0")]
    [InlineData("0.4.1+9fd16ad", "0.4.1")]
    [InlineData("Servix 1.2.3", "1.2.3")]
    public void Lee_el_numero_de_version(string text, string expected)
    {
        Assert.Equal(Version.Parse(expected), Updater.Parse(text));
    }

    [Fact]
    public void Las_notas_se_muestran_sin_markdown_y_en_el_idioma_de_la_interfaz()
    {
        var md = "## Servix 1.0\n\n- **Nuevo** botón `x`\n\n---\n\n**English:** new button";
        var plain = Updater.PlainNotes(md);

        Assert.Equal(L.En ? "English: new button" : "Servix 1.0\n\n- Nuevo botón x", plain);
    }
}

public class XdebugTests
{
    [Fact]
    public void Crea_launch_json_y_no_lo_duplica()
    {
        var dir = Path.Combine(Path.GetTempPath(), "servix-xd-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            Assert.True(Xdebug.WriteVsCodeLaunch(dir));
            Assert.False(Xdebug.WriteVsCodeLaunch(dir));
            var text = File.ReadAllText(Path.Combine(dir, ".vscode", "launch.json"));
            Assert.Contains("\"port\": 9003", text);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Conserva_los_comentarios_de_un_launch_json_existente()
    {
        var dir = Path.Combine(Path.GetTempPath(), "servix-xd-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(dir, ".vscode"));
        var file = Path.Combine(dir, ".vscode", "launch.json");
        File.WriteAllText(file, "{\n  // mi comentario\n  \"version\": \"0.2.0\",\n  \"configurations\": [\n    { \"name\": \"Node\", \"type\": \"node\", \"request\": \"launch\" },\n  ]\n}\n");
        try
        {
            Assert.True(Xdebug.WriteVsCodeLaunch(dir));
            var text = File.ReadAllText(file);
            Assert.Contains("// mi comentario", text);
            Assert.Contains("\"type\": \"node\"", text);
            Assert.Contains("\"port\": 9003", text);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class ThemeTests
{
    [Fact]
    public void Los_tonos_suaves_quedan_entre_el_color_y_el_fondo()
    {
        var tint = Theme.Tint(Theme.Primary, .9f);
        // En el tema claro, un 90 % hacia el blanco: casi blanco pero con algo de azul.
        if (!Theme.Dark) Assert.True(tint.R > 200 && tint.B > tint.R);
    }
}

public class GitProjectsTests
{
    [Theory]
    [InlineData("https://github.com/laravel/laravel.git", "laravel")]
    [InlineData("https://gitlab.com/grupo/Mi_Proyecto/", "mi-proyecto")]
    [InlineData("git@github.com:usuario/tienda.online.git", "tienda-online")]
    public void Sugiere_el_nombre_de_la_carpeta(string url, string name)
    {
        Assert.Equal(name, GitProjects.SuggestName(url));
    }

    [Theory]
    [InlineData("https://github.com/a/b.git", true)]
    [InlineData("git@github.com:a/b.git", true)]
    [InlineData("ssh://git@host:22/a/b", true)]
    [InlineData("github.com/a/b", false)]
    [InlineData("hola mundo", false)]
    public void Reconoce_direcciones_de_repositorio(string url, bool ok)
    {
        Assert.Equal(ok, GitProjects.ValidateUrl(url) == null);
    }

    [Fact]
    public void El_env_de_laravel_apunta_a_mysql_y_mailpit_de_servix()
    {
        // Laravel 11+ trae SQLite por defecto y la configuración de MySQL comentada.
        var example = "APP_URL=http://localhost\nDB_CONNECTION=sqlite\n# DB_HOST=127.0.0.1\n# DB_DATABASE=laravel\nMAIL_MAILER=log\nMAIL_PORT=2525";
        var env = GitProjects.LaravelEnv(example, new Config { MySqlPort = 3307, MailpitSmtpPort = 1025 }, "tienda", "https://tienda.test");

        Assert.Contains("APP_URL=https://tienda.test", env);
        Assert.Contains("DB_CONNECTION=mysql", env);
        Assert.Contains("DB_HOST=127.0.0.1", env);
        Assert.Contains("DB_PORT=3307", env);
        Assert.Contains("DB_DATABASE=tienda", env);
        Assert.Contains("MAIL_MAILER=smtp", env);
        Assert.Contains("MAIL_PORT=1025", env);
        Assert.DoesNotContain("#", env);
    }
}

public class SchedulerTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 10, 0, 0);

    [Fact]
    public void Espera_un_ciclo_entero_antes_de_la_primera_vez()
    {
        var t = new ScheduledTask { Minutes = 5 };
        Assert.False(Scheduler.Due(t, T0.AddMinutes(4), null, T0));
        Assert.True(Scheduler.Due(t, T0.AddMinutes(5), null, T0));
    }

    [Fact]
    public void Respeta_el_intervalo_y_la_pausa()
    {
        var t = new ScheduledTask { Minutes = 1 };
        // El temporizador no es exacto: unos segundos antes también cuenta.
        Assert.True(Scheduler.Due(t, T0.AddSeconds(57), T0, T0));
        Assert.False(Scheduler.Due(t, T0.AddSeconds(30), T0, T0));
        t.Enabled = false;
        Assert.False(Scheduler.Due(t, T0.AddHours(1), T0, T0));
    }

    [Theory]
    [InlineData(1, "cada minuto")]
    [InlineData(15, "cada 15 min")]
    [InlineData(60, "cada hora")]
    [InlineData(120, "cada 2 h")]
    [InlineData(90, "cada 90 min")]
    [InlineData(1440, "cada día")]
    public void Describe_el_intervalo(int minutes, string text)
    {
        if (!L.En) Assert.Equal(text, Scheduler.Every(minutes));
    }

    [Fact]
    public async Task Ejecuta_el_comando_en_su_carpeta_y_guarda_la_salida()
    {
        using var www = new TempWww();
        var dir = www.Folder("proyecto");
        var t = new ScheduledTask { Name = "prueba-" + Guid.NewGuid().ToString("N")[..6], Command = "cd & echo hola & exit /b 3", Folder = dir };
        try
        {
            var code = await Scheduler.RunAsync(www.Config, t, "");
            Assert.Equal(3, code);
            Assert.Equal(3, Scheduler.Last(t.Name)?.Code);
            var log = File.ReadAllText(Scheduler.LogFile(t.Name));
            Assert.Contains(dir, log);
            Assert.Contains("hola", log);
        }
        finally { File.Delete(Scheduler.LogFile(t.Name)); }
    }
}

public class LanTests
{
    [Theory]
    [InlineData("192.168.1.3", true)]
    [InlineData("10.0.0.8", true)]
    [InlineData("172.20.5.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("8.8.8.8", false)]
    public void Reconoce_ips_de_red_local(string ip, bool expected)
    {
        Assert.Equal(expected, Lan.IsPrivate(System.Net.IPAddress.Parse(ip)));
    }

    [Fact]
    public void Solo_los_sitios_activados_escuchan_en_la_red_local()
    {
        var c = new Config();
        c.LanSites["blog"] = 8801;
        c.LanSites["app"] = 8802;
        var sites = new List<Site>
        {
            new("blog.test", @"C:\www\blog", "blog", @"C:\www\blog"),
            new("app.test", "", "app", "", 5173),
            new("otro.test", @"C:\www\otro", "otro", @"C:\www\otro"),
        };

        var conf = Lan.ApacheConf(c, sites, _ => null);

        Assert.Contains("Listen 8801", conf);
        Assert.Contains("SetEnv SERVIX_LOCAL_HOST blog.test", conf);
        Assert.Contains("SetEnv SERVIX_SCHEME http", conf);
        Assert.Contains("ProxyPass / http://localhost:5173/ upgrade=websocket", conf);
        Assert.DoesNotContain("otro.test", conf);
        Assert.Equal("", Lan.ApacheConf(new Config(), sites, _ => null));
    }
}

public class BackupTests
{
    [Fact]
    public void Cada_motor_guarda_sus_copias_en_su_carpeta()
    {
        var c = new Config();
        Assert.EndsWith(@"backups\mysql", DbBackup.MySql(c, new MySqlService(c)).Dir);
        Assert.EndsWith(@"backups\mariadb", DbBackup.MariaDb(c, new MariaDbService(c)).Dir);
        Assert.EndsWith(@"backups\postgresql", DbBackup.Postgres(c, new PostgresService(c)).Dir);
    }

    [Fact]
    public void Lee_las_bases_de_datos_de_una_copia()
    {
        var zip = Path.Combine(Path.GetTempPath(), "servix-bk-" + Guid.NewGuid().ToString("N")[..8] + ".zip");
        using (var a = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            a.CreateEntry("tienda.sql");
            a.CreateEntry("blog.sql");
            a.CreateEntry("leeme.txt");
        }
        try { Assert.Equal(["tienda", "blog"], DbBackup.Contents(zip)); }
        finally { File.Delete(zip); }
    }
}

public class NetTests
{
    [Fact]
    public void Sabe_que_programa_escucha_en_un_puerto()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            Assert.Contains(Environment.ProcessId, Net.ListenerPids(port)!);
            var me = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
            Assert.True(Net.IsListeningBy(port, [me]));
            // Otro programa en el puerto: no cuenta como "encendido".
            Assert.False(Net.IsListeningBy(port, ["httpd"]));
        }
        finally { listener.Stop(); }
    }
}

public class PhpIniTests
{
    [Fact]
    public void El_php_ini_nuevo_trae_mysql_y_las_extensiones_habituales()
    {
        var dir = Path.Combine(Path.GetTempPath(), "servix-php-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(dir, "ext"));
        foreach (var e in new[] { "mysqli", "pdo_mysql", "mbstring", "curl", "exif" }) File.WriteAllText(Path.Combine(dir, "ext", $"php_{e}.dll"), "");
        try
        {
            var dev = "; On windows:\n;   extension=mysqli\n;extension_dir = \"ext\"\n;extension=curl\n;extension=mbstring\n;extension=exif      ; Must be after mbstring\n;extension=mysqli\n;extension=pdo_mysql\n;extension=oci8_19\n;extension=xsl\nmemory_limit = 128M\nupload_max_filesize = 2M\n";
            var ini = ApacheService.DevelopmentIni(dev, dir);

            Assert.Contains($"extension_dir = \"{dir.Replace('\\', '/')}/ext\"", ini);
            Assert.Contains("\nextension=mysqli\n", ini);
            Assert.Contains(";   extension=mysqli", ini);  // el ejemplo de la documentación no se toca (no se carga dos veces)
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(ini, "(?m)^extension=mysqli"));
            Assert.Contains("\nextension=pdo_mysql\n", ini);
            Assert.Contains("\nextension=curl\n", ini);
            Assert.Contains("\nextension=exif      ; Must be after mbstring", ini);
            Assert.Contains(";extension=xsl", ini);      // no está la DLL: se deja como estaba
            Assert.Contains(";extension=oci8_19", ini);  // no es de las habituales
            Assert.Contains("memory_limit = 512M", ini);
            Assert.Contains("upload_max_filesize = 128M", ini);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class SiteArchiveTests
{
    [Fact]
    public void No_exporta_dependencias_que_se_pueden_reinstalar()
    {
        using var www = new TempWww();
        var app = www.Folder("app", "composer.json", "package.json");
        var plain = www.Folder("plano");

        Assert.True(SiteArchive.Skip(@"node_modules\vite\index.js", app));
        Assert.True(SiteArchive.Skip(@"vendor\autoload.php", app));
        Assert.False(SiteArchive.Skip(@"src\vendor\lib.php", app));     // solo en la raíz
        Assert.False(SiteArchive.Skip(@"vendor\lib.php", plain));       // sin composer.json, vendor es del proyecto
        Assert.False(SiteArchive.Skip(@"wp-content\uploads\foto.jpg", app));
    }

    [Fact]
    public void Detecta_el_motor_y_la_base_de_datos_del_proyecto()
    {
        using var www = new TempWww();
        var c = www.Config; c.MySqlPort = 3306; c.MariaDbPort = 3307;
        string Env(string name, string text) { var d = www.Folder(name); File.WriteAllText(Path.Combine(d, ".env"), text); return d; }
        string Wp(string name, string text) { var d = www.Folder(name); File.WriteAllText(Path.Combine(d, "wp-config.php"), text); return d; }
        (string, string)? Detect(string dir, string site, Func<string, string, bool>? exists = null) =>
            SiteDb.Detect(dir, site, c, exists ?? ((_, _) => false)) is var (e, db, _) ? (e, db) : null;

        Assert.Equal(("mysql", "mi_blog"), Detect(Wp("blog", "<?php\ndefine( 'DB_NAME', 'mi_blog' );\n"), "blog"));
        Assert.Equal(("mariadb", "blog2"), Detect(Wp("blog2", "<?php\ndefine('DB_NAME','blog2');\ndefine('DB_HOST','127.0.0.1:3307');"), "blog2"));
        Assert.Equal(("mysql", "tienda_db"), Detect(Env("tienda", "APP_NAME=Tienda\nDB_CONNECTION=mysql\nDB_DATABASE=\"tienda_db\"\n"), "tienda"));
        Assert.Equal(("postgres", "pg_app"), Detect(Env("pg", "DB_CONNECTION=pgsql\nDB_PORT=5432\nDB_DATABASE=pg_app\n"), "pg"));
        Assert.Equal(("mariadb", "m1"), Detect(Env("m1", "DB_CONNECTION=mariadb\nDB_DATABASE=m1\n"), "m1"));
        Assert.Equal(("mariadb", "m2"), Detect(Env("m2", "DB_CONNECTION=mysql\nDB_PORT=3307\nDB_DATABASE=m2\n"), "m2"));
        Assert.Null(Detect(Env("lite", "DB_CONNECTION=sqlite\nDB_DATABASE=database.sqlite\n"), "lite"));
        // Sin configuración: una base con el nombre del sitio en algún motor.
        var other = www.Folder("mi-app");
        Assert.Equal(("postgres", "mi_app"), Detect(other, "mi-app", (e, n) => e == "postgres" && n == "mi_app"));
        Assert.Null(Detect(other, "mi-app"));
    }

    [Fact]
    public void Los_zip_de_la_v052_sin_motor_se_leen_como_MySQL()
    {
        var old = """{"Name":"blog","Host":"blog.test","Url":"http://blog.test","Database":"blog","Php":null,"ProxyPort":0,"ServixVersion":"0.5.2","Exported":"2026-12-25T19:45:00"}""";
        var m = System.Text.Json.JsonSerializer.Deserialize<SiteManifest>(old)!;
        Assert.Null(m.Engine);
        using var www = new TempWww();
        var dbs = new SiteDbServices(new MySqlService(www.Config), new MariaDbService(www.Config), new PostgresService(www.Config));
        Assert.Equal("mysql", SiteArchive.EngineFor(m, dbs, www.Config)!.Id);
        Assert.Equal("postgres", SiteArchive.EngineFor(m with { Engine = "postgres" }, dbs, www.Config)!.Id);
        Assert.Null(SiteArchive.EngineFor(m with { Database = null }, dbs, www.Config));
        Assert.Null(m.Settings); // tampoco trae ajustes: se importa como antes
    }

    [Fact]
    public void La_configuracion_propia_se_adapta_al_sitio_nuevo()
    {
        var conf = "<VirtualHost *:80>\n    ServerName tienda.test\n    ServerAlias *.tienda.test www.tienda.test\n" +
                   "    DocumentRoot \"D:/Viejo/www/tienda/public\"\n    <Directory \"D:/Viejo/www/tienda/public\">\n" +
                   "    SSLCertificateFile \"D:/ServixViejo/etc/ssl/site.crt\"\n    # mitienda.test no se toca\n</VirtualHost>";
        var result = SiteSettings.AdaptConf(conf, "tienda.test", "tienda2.test",
            [("D:/Viejo/www/tienda/public", "C:/Servix/www/tienda2/public"), ("D:/Viejo/www/tienda", "C:/Servix/www/tienda2"), ("D:/ServixViejo", "C:/Servix")]);

        Assert.Contains("ServerName tienda2.test", result);
        Assert.Contains("ServerAlias *.tienda2.test www.tienda2.test", result);
        Assert.Contains("DocumentRoot \"C:/Servix/www/tienda2/public\"", result);
        Assert.Contains("SSLCertificateFile \"C:/Servix/etc/ssl/site.crt\"", result);
        Assert.Contains("mitienda.test no se toca", result);
        Assert.DoesNotContain("Viejo", result);
    }

    [Fact]
    public void Si_la_carpeta_publica_es_la_del_sitio_se_cambia_una_sola_vez()
    {
        var conf = "DocumentRoot \"D:/www/pgapp\"\n<Directory \"D:/www/pgapp\">\nAlias /x \"D:/www/pgapp-otro\"";
        var result = SiteSettings.AdaptConf(conf, "pgapp.test", "pgapp5.test",
            [("D:/www/pgapp", "D:/www/pgapp5"), ("D:/www/pgapp", "D:/www/pgapp5"), ("D:/Servix", "D:/Servix")]);
        Assert.Equal("DocumentRoot \"D:/www/pgapp5\"\n<Directory \"D:/www/pgapp5\">\nAlias /x \"D:/www/pgapp-otro\"", result);
    }

    [Fact]
    public void Elige_puerto_para_el_movil_y_nombres_de_tareas_libres()
    {
        Assert.Equal(8805, SiteSettings.PickLanPort(8805, [8800], _ => false));          // el de la otra PC, libre
        Assert.Equal(8801, SiteSettings.PickLanPort(8800, [8800], _ => false));          // ocupado por otro sitio
        Assert.Equal(8802, SiteSettings.PickLanPort(8801, [8800], p => p == 8801));      // ocupado por otro programa
        Assert.Null(SiteSettings.PickLanPort(null, Enumerable.Range(8800, 100).ToList(), _ => false));

        Assert.Equal("laravel-tienda2", SiteSettings.FreeTaskName("laravel-tienda2", ["laravel-tienda"]));
        Assert.Equal("copia-3", SiteSettings.FreeTaskName("copia", ["copia", "COPIA-2"]));
    }

    [Fact]
    public void Los_ajustes_viajan_en_el_manifiesto()
    {
        var settings = new SiteSettings(8803, [new SiteTaskSetting("laravel-tienda", Scheduler.LaravelCommand, "", 1, true)],
            true, false, "D:/www/tienda", "D:/www/tienda/public", "D:/Servix");
        var m = new SiteManifest("tienda", "tienda.test", "http://tienda.test", "tienda", null, 0, "0.5.3", DateTime.Now, "mysql", settings);
        var back = System.Text.Json.JsonSerializer.Deserialize<SiteManifest>(System.Text.Json.JsonSerializer.Serialize(m))!;

        Assert.Equal(8803, back.Settings!.LanPort);
        Assert.Equal(Scheduler.LaravelCommand, back.Settings.Tasks.Single().Command);
        Assert.True(back.Settings.CustomApache);
        Assert.False(back.Settings.IsEmpty);
        Assert.True((settings with { LanPort = null, Tasks = [], CustomApache = false }).IsEmpty);
    }

    [Fact]
    public void El_env_de_Laravel_apunta_al_motor_correcto()
    {
        using var www = new TempWww();
        var c = www.Config;
        var dbs = new SiteDbServices(new MySqlService(c), new MariaDbService(c), new PostgresService(c));
        var pg = SiteDb.For("postgres", dbs, c);
        var env = GitProjects.LaravelEnv("DB_CONNECTION=mysql\nDB_HOST=x\nDB_PORT=3306\nDB_DATABASE=a\nDB_USERNAME=u\nDB_PASSWORD=p",
            c, "a_2", "http://a2.test", SiteArchive.LaravelConnection(pg, ""), pg.Port, pg.User, pg.Password);
        Assert.Contains("DB_CONNECTION=pgsql", env);
        Assert.Contains($"DB_PORT={c.PostgresPort}", env);
        Assert.Contains("DB_USERNAME=postgres", env);
        Assert.Contains("DB_DATABASE=a_2", env);
        var maria = SiteDb.For("mariadb", dbs, c);
        Assert.Equal("mariadb", SiteArchive.LaravelConnection(maria, "DB_CONNECTION=mariadb\n"));
        Assert.Equal("mysql", SiteArchive.LaravelConnection(maria, "DB_CONNECTION=mysql\n")); // Laravel 10 no tiene "mariadb"
    }

    [Fact]
    public void Ajusta_wp_config_a_esta_pc()
    {
        var text = "<?php\ndefine( 'DB_NAME', 'prod' );\ndefine('DB_USER', \"admin\");\ndefine( 'DB_PASSWORD', 'x' );\ndefine( 'DB_HOST', 'db.server.com' );\n$table_prefix = 'wpx_';\n";
        var result = SiteArchive.WordPressConfig(text, "blog_2", "se'cret", 3307);

        Assert.Contains("define( 'DB_NAME', 'blog_2' )", result);
        Assert.Contains("define( 'DB_USER', 'root' )", result);
        Assert.Contains("define( 'DB_PASSWORD', 'se\\'cret' )", result);
        Assert.Contains("define( 'DB_HOST', '127.0.0.1:3307' )", result);
        Assert.Equal("wpx_", SiteArchive.TablePrefix(result));
        Assert.Equal("wp_", SiteArchive.TablePrefix("<?php"));
    }

    [Fact]
    public void Cambia_la_direccion_fijada_en_wp_config()
    {
        var text = "<?php\ndefine( 'DB_NAME', 'x' );\ndefine( 'WP_HOME', 'http://viejo.test' ); // comentario\ndefine('WP_SITEURL','http://viejo.test');\n";
        var result = SiteArchive.WordPressConfig(text, "x", "", 3306, "https://nuevo.test");

        Assert.Contains("define( 'WP_HOME', 'https://nuevo.test' ); // comentario", result);
        Assert.Contains("define( 'WP_SITEURL', 'https://nuevo.test' )", result);
        // Si wp-config.php no la fija, no se añade.
        Assert.DoesNotContain("WP_HOME", SiteArchive.WordPressConfig("<?php\ndefine( 'DB_NAME', 'x' );", "x", "", 3306, "https://nuevo.test"));
    }

    [Fact]
    public void El_reemplazo_de_dominio_respeta_los_datos_serializados()
    {
        // Se ejecutan las funciones del script con el PHP de Servix (si hay alguno instalado en esta PC).
        var php = new[] { @"D:\Servix\bin\php", Path.Combine(Paths.Root, "bin", "php") }.Where(Directory.Exists)
            .SelectMany(Directory.GetDirectories).Select(d => Path.Combine(d, "php.exe")).FirstOrDefault(File.Exists);
        if (php == null) return;
        var functions = SiteArchive.SearchReplacePhp;
        functions = functions[functions.IndexOf("function svx_replace")..functions.IndexOf("$changed = 0;")];
        var script = Path.Combine(Path.GetTempPath(), "servix-sr-" + Guid.NewGuid().ToString("N")[..8] + ".php");
        File.WriteAllText(script, "<?php\n" + functions + """
            $pairs = ['http://viejo.test' => 'https://nuevo-largo.test', 'http:\/\/viejo.test' => 'https:\/\/nuevo-largo.test', 'viejo.test' => 'nuevo-largo.test'];
            $data = serialize(['url' => 'http://viejo.test/a', 'n' => 5, 'sub' => ['x' => 'correo@viejo.test'], 'json' => '{"u":"http:\/\/viejo.test"}']);
            $out = svx_replace($data, $pairs);
            $u = unserialize($out);
            echo $u['url'], '|', $u['sub']['x'], '|', $u['json'], '|', $u['n'], '|', svx_replace('texto http://viejo.test', $pairs);
            """);
        try
        {
            var (code, output) = Proc.Run(php, $"-n \"{script}\"");
            Assert.Equal(0, code);
            Assert.Equal("https://nuevo-largo.test/a|correo@nuevo-largo.test|{\"u\":\"https:\\/\\/nuevo-largo.test\"}|5|texto https://nuevo-largo.test", output.Trim());
        }
        finally { File.Delete(script); }
    }

    [Fact]
    public void Elige_un_nombre_libre_para_la_base_de_datos()
    {
        Assert.Equal("blog", SiteArchive.FreeDatabaseName("blog", _ => false));
        Assert.Equal("blog_3", SiteArchive.FreeDatabaseName("blog", n => n is "blog" or "blog_2"));
    }
}
