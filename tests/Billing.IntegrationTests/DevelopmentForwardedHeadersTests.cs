using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Billing.IntegrationTests;

/// <summary>Checks that only explicitly trusted development proxies can supply the HTTPS scheme.</summary>
public sealed class DevelopmentForwardedHeadersTests
{
    /// <summary>Untrusted peers cannot bypass HTTPS redirection using a forwarded header.</summary>
    [Theory]
    [InlineData("127.0.0.1", HttpStatusCode.OK)]
    [InlineData("127.0.0.2", HttpStatusCode.TemporaryRedirect)]
    public async Task SchemeHeader_IsAcceptedOnlyFromConfiguredProxy(string remoteAddress, HttpStatusCode expected)
    {
        using var factory = CreateFactory("Development", "127.0.0.1");
        using var client = factory.CreateClient();
        var response = await factory.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(remoteAddress);
            context.Request.Scheme = "http";
            context.Request.Host = new Microsoft.AspNetCore.Http.HostString("localhost");
            context.Request.Path = "/health";
            context.Request.Headers["X-Forwarded-Proto"] = "https";
        });

        Assert.Equal((int)expected, response.Response.StatusCode);
    }

    /// <summary>Proxy trust cannot silently weaken production or accept network ranges.</summary>
    [Theory]
    [InlineData("Production", "127.0.0.1")]
    [InlineData("Development", "0.0.0.0/0")]
    public void UnsafeProxyConfiguration_FailsStartup(string environment, string address)
    {
        using var factory = CreateFactory(environment, address);
        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    /// <summary>Enabling accounts does not bypass the production guard or missing MFA configuration.</summary>
    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public void Accounts_RequireDevelopmentAndMfa(string environment)
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Billing:Accounts:Enabled"] = "true",
                ["Billing:Identity:Authority"] = "https://issuer.example/",
                ["Billing:Identity:Origin"] = "https://identity.example/",
                ["Billing:Identity:Audience"] = "https://billing.example/",
                ["Billing:Identity:MfaClaimNamespace"] = "",
                ["ConnectionStrings:Billing"] = "Server=localhost;Database=Billing"
            }));
        });
        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    /// <summary>Invalid private CA configuration fails before account routes can serve requests.</summary>
    [Fact]
    public void Accounts_InvalidIdentityCaFailsStartup()
    {
        var caPath = Path.GetTempFileName();
        try
        {
            File.WriteAllText(caPath, "not a certificate");
            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Billing:Accounts:Enabled"] = "true",
                    ["Billing:Identity:Authority"] = "https://issuer.example/",
                    ["Billing:Identity:Origin"] = "https://identity.example/",
                    ["Billing:Identity:Audience"] = "https://billing.example/",
                    ["Billing:Identity:MfaClaimNamespace"] = "https://claims.example/",
                    ["Billing:Identity:AllowedClients:0"] = "client",
                    ["Billing:Identity:TrustCaFile"] = caPath,
                    ["ConnectionStrings:Billing"] = "Server=localhost;Database=Billing"
                }));
            });
            Assert.Throws<ArgumentException>(() => factory.CreateClient());
        }
        finally
        {
            File.Delete(caPath);
        }
    }

    private static WebApplicationFactory<Program> CreateFactory(string environment, string address) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Billing:TrustedProxyAddresses:0"] = address,
                ["https_port"] = "443"
            }));
        });
}
