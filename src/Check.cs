namespace Servix;

/// <summary>Servix.exe --check : valida la configuración y escribe el resultado en logs\check.txt.</summary>
public static class Check
{
    public static int Run()
    {
        var cfg = Config.Load();
        var apache = new ApacheService(cfg);
        var mysql = new MySqlService(cfg);
        var mail = new MailpitService(cfg);
        var lines = new List<string>();
        bool ok = true;

        lines.Add($"Apache:  {apache.Dir ?? "NO ENCONTRADO"}");
        lines.Add($"PHP:     {apache.PhpDir ?? "NO ENCONTRADO"}");
        lines.Add($"MySQL:   {mysql.Dir ?? "NO ENCONTRADO"}");
        lines.Add($"Mailpit: {mail.Dir ?? "NO ENCONTRADO"}");
        lines.Add($"Datos:   {cfg.MySqlDataDir} ({(Directory.Exists(cfg.MySqlDataDir) ? "existe" : "NO EXISTE")})");
        foreach (var s in VirtualHosts.Scan(cfg)) lines.Add($"Sitio:   {s.Host} -> {s.DocumentRoot}");

        if (apache.Dir != null && apache.PhpDir != null)
        {
            var (code, output) = apache.TestConfig();
            lines.Add($"Apache -t: {(code == 0 ? "OK" : "ERROR")} {output}");
            ok &= code == 0;
        }
        var nginx = new NginxService(cfg);
        if (nginx.Dir != null && nginx.PhpDir != null)
        {
            var (code, output) = nginx.TestConfig();
            lines.Add($"Nginx -t: {(code == 0 ? "OK" : "ERROR")} {output.Replace(Environment.NewLine, " | ")}");
            ok &= code == 0;
        }
        var redis = new RedisService(cfg);
        var memc = new MemcachedService(cfg);
        lines.Add($"Redis:     {redis.Dir ?? "NO ENCONTRADO"}");
        lines.Add($"Memcached: {memc.Dir ?? "NO ENCONTRADO"}");
        if (mysql.Dir != null)
        {
            var (code, output) = mysql.TestConfig();
            lines.Add($"MySQL --validate-config: {(code == 0 ? "OK" : "ERROR")} {output}");
            ok &= code == 0;
        }

        Directory.CreateDirectory(Paths.Logs);
        File.WriteAllLines(Path.Combine(Paths.Logs, "check.txt"), lines);
        return ok ? 0 : 1;
    }
}
