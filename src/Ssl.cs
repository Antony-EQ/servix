using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Servix;

/// <summary>
/// Certificados HTTPS locales: una autoridad propia (Servix Local CA) que se instala una sola vez
/// en el almacén de confianza del usuario, y un certificado para localhost + todos los sitios .test.
/// </summary>
public static class Ssl
{
    private static string Dir => Path.Combine(Paths.Etc, "ssl");
    public static string Folder => Dir;
    public static string CaCert => Path.Combine(Dir, "servix-ca.crt");
    private static string CaKey => Path.Combine(Dir, "servix-ca.key");
    public static string SiteCert => Path.Combine(Dir, "sites.crt");
    public static string SiteKey => Path.Combine(Dir, "sites.key");
    private static string SiteNames => Path.Combine(Dir, "sites.txt");

    /// <summary>Crea la CA si no existe. Con <paramref name="trust"/> la instala en Windows (pide confirmación una vez).</summary>
    public static void EnsureCa(bool trust, Action<string>? log = null)
    {
        Directory.CreateDirectory(Dir);
        if (!File.Exists(CaCert) || !File.Exists(CaKey))
        {
            using var rsa = RSA.Create(2048);
            var req = new CertificateRequest("CN=Servix Local CA, O=Servix", rsa,
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            req.CertificateExtensions.Add(new X509KeyUsageExtension(
                X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
            using var ca = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(10));
            File.WriteAllText(CaCert, ca.ExportCertificatePem());
            File.WriteAllText(CaKey, rsa.ExportPkcs8PrivateKeyPem());
            File.Delete(SiteNames); // fuerza regenerar el certificado de sitios con la CA nueva
            log?.Invoke(L.T("SSL: autoridad local Servix creada."));
        }

        if (!trust) return;
        using var caPublic = X509Certificate2.CreateFromPem(File.ReadAllText(CaCert));
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        if (store.Certificates.Find(X509FindType.FindByThumbprint, caPublic.Thumbprint, false).Count > 0) return;
        try
        {
            store.Add(caPublic); // Windows muestra una ventana de confirmación
            log?.Invoke(L.T("SSL: certificado Servix instalado como confiable en Windows."));
        }
        catch (CryptographicException)
        {
            log?.Invoke(L.T("SSL: no se instaló el certificado; el navegador mostrará 'conexión no segura'."));
        }
    }

    /// <summary>¿La CA de Servix está en el almacén de confianza del usuario?</summary>
    public static bool IsTrusted()
    {
        if (!File.Exists(CaCert)) return false;
        using var ca = X509Certificate2.CreateFromPem(File.ReadAllText(CaCert));
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        return store.Certificates.Find(X509FindType.FindByThumbprint, ca.Thumbprint, false).Count > 0;
    }

    /// <summary>127.0.0.1, ::1 y las IPv4 de tu red local (para abrir los sitios desde otro equipo por https).</summary>
    public static List<System.Net.IPAddress> LocalIps()
    {
        var list = new List<System.Net.IPAddress> { System.Net.IPAddress.Loopback, System.Net.IPAddress.IPv6Loopback };
        try
        {
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Loopback
                    or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel) continue;
                foreach (var a in ni.GetIPProperties().UnicastAddresses)
                {
                    var ip = a.Address;
                    if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                    if (ip.ToString().StartsWith("169.254.")) continue; // sin red (APIPA)
                    if (!list.Contains(ip)) list.Add(ip);
                }
            }
        }
        catch { /* sin acceso a la lista de redes */ }
        return list;
    }

    /// <summary>La IPv4 de la red con salida a internet (la que usarían otros equipos para entrar).</summary>
    public static string? PrimaryIp()
    {
        try
        {
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                var props = ni.GetIPProperties();
                if (!props.GatewayAddresses.Any(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                                                     && !g.Address.Equals(System.Net.IPAddress.Any))) continue;
                var ip = props.UnicastAddresses.Select(a => a.Address)
                    .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
                if (ip != null) return ip.ToString();
            }
        }
        catch { /* sin acceso a la lista de redes */ }
        return null;
    }

    /// <summary>Datos para el administrador de certificados.</summary>
    public sealed record Info(bool CaExists, bool CaTrusted, string? CaThumbprint, DateTime? CaExpires,
        bool SiteExists, DateTime? SiteExpires, string[] SiteNames);

    public static Info Describe()
    {
        bool caExists = File.Exists(CaCert);
        string? thumb = null; DateTime? caExp = null;
        if (caExists)
        {
            using var ca = X509Certificate2.CreateFromPem(File.ReadAllText(CaCert));
            thumb = ca.Thumbprint; caExp = ca.NotAfter;
        }
        bool siteExists = File.Exists(SiteCert);
        DateTime? siteExp = null;
        var names = Array.Empty<string>();
        if (siteExists)
        {
            using var site = X509Certificate2.CreateFromPem(File.ReadAllText(SiteCert));
            siteExp = site.NotAfter;
            var ext = site.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
            if (ext != null)
                names = ext.EnumerateDnsNames().Concat(ext.EnumerateIPAddresses().Select(ip => ip.ToString())).ToArray();
        }
        return new Info(caExists, IsTrusted(), thumb, caExp, siteExists, siteExp, names);
    }

    /// <summary>Quita la autoridad de Servix del almacén de confianza (Windows pide confirmación).</summary>
    public static bool Untrust()
    {
        if (!File.Exists(CaCert)) return false;
        using var ca = X509Certificate2.CreateFromPem(File.ReadAllText(CaCert));
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        try
        {
            foreach (var c in store.Certificates.Find(X509FindType.FindByThumbprint, ca.Thumbprint, false)) store.Remove(c);
            return true;
        }
        catch (CryptographicException) { return false; } // el usuario dijo que no
    }

    /// <summary>Borra el certificado de sitios: se vuelve a generar al iniciar o recargar el servidor web.</summary>
    public static void ResetSiteCert()
    {
        foreach (var f in new[] { SiteCert, SiteKey, SiteNames })
            if (File.Exists(f)) File.Delete(f);
    }

    /// <summary>Genera (o reutiliza) el certificado para localhost y los sitios indicados.</summary>
    public static void EnsureSiteCert(IEnumerable<string> hosts, Action<string>? log = null)
    {
        EnsureCa(trust: false, log);
        var names = new[] { "localhost" }
            .Concat(hosts.SelectMany(h => new[] { h, "*." + h }))
            .Distinct().ToArray();
        var ips = LocalIps();
        var key = string.Join("\n", names.Concat(ips.Select(ip => ip.ToString())));

        if (File.Exists(SiteCert) && File.Exists(SiteKey) && File.Exists(SiteNames)
            && File.ReadAllText(SiteNames) == key)
        {
            using var existing = X509Certificate2.CreateFromPem(File.ReadAllText(SiteCert));
            if (existing.NotAfter > DateTime.Now.AddDays(30)) return;
        }

        using var ca = X509Certificate2.CreateFromPemFile(CaCert, CaKey);
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=Servix sitios locales, O=Servix", rsa,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1")], false)); // autenticación de servidor
        var san = new SubjectAlternativeNameBuilder();
        foreach (var n in names) san.AddDnsName(n);
        foreach (var ip in ips) san.AddIpAddress(ip);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, true, false));

        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        using var cert = req.Create(ca, DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(397), serial);
        File.WriteAllText(SiteCert, cert.ExportCertificatePem());
        File.WriteAllText(SiteKey, rsa.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(SiteNames, key);
        log?.Invoke(L.T($"SSL: certificado generado para {names.Length / 2} sitio(s), localhost y {ips.Count} IP(s)."));
    }
}
