using System.Net;
using Bazaar.Server.Tls;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Composition;

/// <summary>Raised when a listener would serve plain text off loopback. The host refuses to start; there is no bypass.</summary>
public sealed class TlsRequiredException(IPAddress address)
    : InvalidOperationException(
        $"Refusing to listen on {address} without TLS: plain ws is allowed only on loopback (docs/design/32 section 2). " +
        $"Configure {TlsComponent.SectionName} (CertificateSource, CertificatePath and KeyPath, or PfxPath), or bind to loopback.")
{
    public IPAddress Address { get; } = address;
}

/// <summary>Applies the TLS decision to the Kestrel listener: loopback may be plain, any other address must serve HTTPS or the host refuses to start.</summary>
public static class HostTlsListener
{
    /// <summary>
    /// Returns null when the address is loopback (plain is allowed) and the certificate when TLS is needed.
    /// Throws <see cref="TlsRequiredException"/> for a non-loopback address with no certificate provider.
    /// </summary>
    public static ServerCertificate? Resolve(IPAddress address, ICertificateProvider? provider)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (TlsPolicy.IsPlainTextAllowed(address))
        {
            return null;
        }

        if (provider is null)
        {
            throw new TlsRequiredException(address);
        }

        // Startup only: Kestrel's configure callback is synchronous. A load failure surfaces here and stops the host.
        return provider.LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    public static void Listen(KestrelServerOptions kestrel, IPAddress address, int port)
    {
        ArgumentNullException.ThrowIfNull(kestrel);
        var certificate = Resolve(address, kestrel.ApplicationServices.GetService<ICertificateProvider>());
        if (certificate is null)
        {
            kestrel.Listen(address, port);
            return;
        }

        // Kestrel keeps the certificate for the life of the listener, so it is not disposed here.
        kestrel.Listen(address, port, listen => listen.UseHttps(certificate.Certificate));
    }
}
