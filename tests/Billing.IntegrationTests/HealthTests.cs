using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Billing.IntegrationTests;

/// <summary>Checks the initial API surface.</summary>
public sealed class HealthTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> factory;

    /// <summary>Creates an API test fixture.</summary>
    /// <param name="factory">The in-memory API host.</param>
    public HealthTests(WebApplicationFactory<Program> factory)
    {
        this.factory = factory;
    }

    /// <summary>Checks that the API reports liveness.</summary>
    [Fact]
    public async Task Health_ReturnsHealthy()
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });

        using var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    /// <summary>Checks that database connectivity is not exposed by default.</summary>
    [Fact]
    public async Task DatabaseHealth_IsNotExposedByDefault()
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });

        using var response = await client.GetAsync("/health/database");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>Checks that the template weather endpoint is not exposed.</summary>
    [Fact]
    public async Task WeatherForecast_IsNotExposed()
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });

        using var response = await client.GetAsync("/weatherforecast");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>Checks that Stripe webhook ingestion is disabled by default.</summary>
    [Fact]
    public async Task StripeWebhook_IsNotExposedByDefault()
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });

        using var response = await client.PostAsync("/v1/webhooks/stripe", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>Checks that payer operations are disabled by default.</summary>
    [Fact]
    public async Task BillingAccounts_AreNotExposedByDefault()
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });

        using var response = await client.PostAsync("/v1/billing-accounts", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
