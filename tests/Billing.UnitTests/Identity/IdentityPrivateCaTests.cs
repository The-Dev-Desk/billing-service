using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Billing.Infrastructure.Identity;

namespace Billing.UnitTests.Identity;

/// <summary>Exercises the Identity client's private CA trust over real TLS.</summary>
public sealed class IdentityPrivateCaTests
{
    /// <summary>Requires the configured CA, matching hostname, valid dates, and server authentication usage.</summary>
    /// <param name="scenario">The certificate scenario to test.</param>
    /// <param name="accepted">Whether the TLS connection should succeed.</param>
    [Theory]
    [InlineData("trusted", true)]
    [InlineData("system-trust", false)]
    [InlineData("untrusted", false)]
    [InlineData("wrong-host", false)]
    [InlineData("expired", false)]
    [InlineData("wrong-usage", false)]
    public async Task PrivateCa_EnforcesTlsValidation(string scenario, bool accepted)
    {
        using var root = CreateRoot();
        using var otherRoot = CreateRoot();
        using var serverKey = RSA.Create(2048);
        using var server = CreateServer(scenario == "untrusted" ? otherRoot : root, serverKey, scenario);
        var caPath = Path.GetTempFileName();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await File.WriteAllTextAsync(caPath, root.ExportCertificatePem(), timeout.Token);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var serve = ServeAsync(listener, server, accepted, timeout.Token);
            using var authorizer = new IdentityOrganizationBillingAuthorizer(
                new Uri($"https://localhost:{port}/"), scenario == "system-trust" ? null : caPath);

            try
            {
                var request = authorizer.IsOwnerWithTenantAccessAsync(Guid.NewGuid(), "test.access.token", timeout.Token);
                if (accepted)
                    Assert.False(await request);
                else
                {
                    var error = await Assert.ThrowsAsync<HttpRequestException>(() => request);
                    Assert.IsAssignableFrom<AuthenticationException>(error.InnerException);
                }
            }
            finally
            {
                await serve;
            }
        }
        finally
        {
            listener.Stop();
            File.Delete(caPath);
        }
    }

    /// <summary>Rejects malformed trust files and certificates that are not CAs.</summary>
    [Fact]
    public void PrivateCa_RejectsInvalidTrustFiles()
    {
        using var root = CreateRoot();
        using var serverKey = RSA.Create(2048);
        using var server = CreateServer(root, serverKey, "trusted");
        var caPath = Path.GetTempFileName();
        try
        {
            File.WriteAllText(caPath, server.ExportCertificatePem());
            Assert.Throws<ArgumentException>(() => new IdentityOrganizationBillingAuthorizer(new Uri("https://localhost/"), caPath));
            File.WriteAllText(caPath, root.ExportCertificatePem() + root.ExportCertificatePem());
            Assert.Throws<ArgumentException>(() => new IdentityOrganizationBillingAuthorizer(new Uri("https://localhost/"), caPath));
        }
        finally
        {
            File.Delete(caPath);
        }
    }

    private static X509Certificate2 CreateRoot()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Billing test root", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(10));
    }

    private static X509Certificate2 CreateServer(X509Certificate2 root, RSA key, string scenario)
    {
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(scenario == "wrong-host" ? "other.example.test" : "localhost");
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new(scenario == "wrong-usage" ? "1.3.6.1.5.5.7.3.2" : "1.3.6.1.5.5.7.3.1") }, true));
        var until = DateTimeOffset.UtcNow.AddDays(scenario == "expired" ? -1 : 1);
        using var certificate = request.Create(root, DateTimeOffset.UtcNow.AddDays(-2), until, RandomNumberGenerator.GetBytes(16));
        using var withKey = certificate.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null);
    }

    private static async Task ServeAsync(TcpListener listener, X509Certificate2 certificate, bool accepted, CancellationToken cancellationToken)
    {
        using var socket = await listener.AcceptTcpClientAsync(cancellationToken);
        await using var stream = new SslStream(socket.GetStream());
        try
        {
            await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, cancellationToken);
            var buffer = new byte[4096];
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (!accepted && read == 0)
                return;
            Assert.True(read > 0);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), cancellationToken);
        }
        catch (Exception exception) when (!accepted && exception is AuthenticationException or IOException)
        {
        }
    }
}
