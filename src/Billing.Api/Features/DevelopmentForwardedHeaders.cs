using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.HttpOverrides;

namespace Billing.Api.Features;

/// <summary>Enables scheme forwarding only from explicitly trusted development proxies.</summary>
internal static class DevelopmentForwardedHeaders
{
    internal static void UseDevelopmentForwardedHeaders(this WebApplication app)
    {
        var addresses = app.Configuration.GetSection("Billing:TrustedProxyAddresses").GetChildren()
            .Select(child => child.Value).ToArray();
        if (addresses.Length == 0)
            return;
        if (!app.Environment.IsDevelopment())
            throw new InvalidOperationException("Trusted proxy configuration is restricted to Development.");

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1
        };
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        foreach (var address in addresses)
        {
            if (!IPAddress.TryParse(address, out var parsed) || parsed.AddressFamily != AddressFamily.InterNetwork ||
                parsed.Equals(IPAddress.Any) || parsed.Equals(IPAddress.Broadcast))
                throw new InvalidOperationException("Trusted proxy addresses must be explicit IPv4 addresses.");
            options.KnownProxies.Add(parsed);
        }
        app.UseForwardedHeaders(options);
    }
}
