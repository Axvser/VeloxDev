using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Http;

namespace VeloxDev.Cli;

/// <summary>HTTPS material and the small amount of HTTP state the hardened endpoint surface needs.</summary>
internal static class HttpHosting
{
    public const string PrincipalItemKey = "veloxdev.principal";

    /// <summary>The two paths served without a bearer token; both are read-only and bound to the configured host.</summary>
    public static bool IsPublicPath(PathString path)
        => string.Equals(path.Value, "/health", StringComparison.OrdinalIgnoreCase)
           || string.Equals(path.Value, "/ready", StringComparison.OrdinalIgnoreCase);

    /// <summary>Normalizes the remote address so an IPv4 client maps to one partition, not two.</summary>
    public static string RemoteIp(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return address.ToString();
    }

    // 受信任代理的 X-Forwarded-For 优先，其余情况取 TCP 对端地址。
    public static IPAddress ClientIp(HttpContext context, TrustedProxySet trustedProxies)
    {
        var address = trustedProxies.ResolveClientIp(context);
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return address;
    }

    public static bool IsSecure(HttpContext context, TrustedProxySet trustedProxies)
        => trustedProxies.IsSecure(context);

    /// <summary>Loads the configured PKCS#12 or PEM certificate, or <c>null</c> for plain HTTP.</summary>
    /// <exception cref="FileNotFoundException">A configured certificate or key file does not exist.</exception>
    public static X509Certificate2? LoadCertificate(CliOptions options)
    {
        if (options.HttpCert is { } pfx)
        {
            var full = Path.GetFullPath(pfx);
            if (!File.Exists(full))
                throw new FileNotFoundException($"The HTTP certificate was not found: {full}", full);
            return X509CertificateLoader.LoadPkcs12FromFile(full, options.HttpCertPassword);
        }

        if (options.HttpCertPem is { } pem)
        {
            var certPath = Path.GetFullPath(pem);
            var keyPath = Path.GetFullPath(options.HttpKeyPem!);
            if (!File.Exists(certPath))
                throw new FileNotFoundException($"The HTTP certificate was not found: {certPath}", certPath);
            if (!File.Exists(keyPath))
                throw new FileNotFoundException($"The HTTP certificate key was not found: {keyPath}", keyPath);

            using var pemCertificate = X509Certificate2.CreateFromPemFile(certPath, keyPath);

            // On Windows Kestrel cannot serve a certificate whose key came from CreateFromPemFile (ephemeral key).
            // Re-importing through PKCS#12 gives it a persisted handle it can use.
            return X509CertificateLoader.LoadPkcs12(pemCertificate.Export(X509ContentType.Pkcs12), null);
        }

        return null;
    }
}

/// <summary>Flips to not-ready when the host starts shutting down; <c>GET /ready</c> answers 503 from then on.</summary>
internal sealed class ReadinessState
{
    private volatile bool _ready = true;

    public bool Ready
    {
        get => _ready;
        set => _ready = value;
    }
}
