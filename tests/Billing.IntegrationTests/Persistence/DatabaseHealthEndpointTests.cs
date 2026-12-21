using System.Net;
using Billing.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises the opt-in development database connectivity probe.</summary>
[Collection("BillingSql")]
public sealed class DatabaseHealthEndpointTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates endpoint tests using an isolated SQL Server.</summary>
    /// <param name="fixture">The migrated SQL Server fixture.</param>
    public DatabaseHealthEndpointTests(SqlFixture fixture)
    {
        this.fixture = fixture;
    }

    /// <summary>Reports database connectivity separately from liveness.</summary>
    [Fact]
    public async Task DatabaseHealth_ReportsConnectivityWithoutAffectingLiveness()
    {
        await using var factory = CreateFactory("Development", fixture.ConnectionString);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        using var database = await client.GetAsync("/health/database");
        using var liveness = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, database.StatusCode);
        Assert.Equal("Healthy", await database.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, liveness.StatusCode);
        Assert.Equal("Healthy", await liveness.Content.ReadAsStringAsync());
    }

    /// <summary>Stops a stalled database check at the health-check deadline.</summary>
    [Fact]
    public async Task DatabaseHealth_StopsStalledDatabaseCheck()
    {
        var contexts = new StalledContextFactory();
        await using var factory = CreateFactory("Development", fixture.ConnectionString).WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDbContextFactory<BillingDbContext>>();
                services.AddSingleton<IDbContextFactory<BillingDbContext>>(contexts);
            }));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        using var response = await client.GetAsync("/health/database");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Unhealthy", await response.Content.ReadAsStringAsync());
        Assert.True(contexts.Cancelled);
        Assert.InRange(stopwatch.Elapsed, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(10));
    }

    /// <summary>Fails the database probe without exposing connection details or failing process liveness.</summary>
    [Fact]
    public async Task DatabaseHealth_UnavailableDatabaseDoesNotExposeDetails()
    {
        var connection = new SqlConnectionStringBuilder(fixture.ConnectionString)
        {
            InitialCatalog = $"missing_{Guid.NewGuid():N}", ConnectTimeout = 2
        }.ConnectionString;
        await using var factory = CreateFactory("Development", connection);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        using var database = await client.GetAsync("/health/database");
        using var liveness = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, database.StatusCode);
        Assert.Equal("Unhealthy", await database.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, liveness.StatusCode);
        Assert.Equal("Healthy", await liveness.Content.ReadAsStringAsync());
    }

    /// <summary>Requires the development environment and an explicit connection.</summary>
    /// <param name="environment">The hosting environment.</param>
    /// <param name="connection">The configured database connection.</param>
    [Theory]
    [InlineData("Production", "Server=localhost;Database=Billing")]
    [InlineData("Development", "")]
    public void DatabaseHealth_RejectsUnsafeConfiguration(string environment, string connection)
    {
        using var factory = CreateFactory(environment, connection);
        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    private static WebApplicationFactory<Program> CreateFactory(string environment, string connection) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Billing:DatabaseHealth:Enabled"] = "true",
                ["ConnectionStrings:Billing"] = connection
            }));
        });

    private sealed class StalledContextFactory : IDbContextFactory<BillingDbContext>
    {
        public bool Cancelled { get; private set; }

        public BillingDbContext CreateDbContext() => throw new NotSupportedException();

        public async Task<BillingDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Cancelled = true;
                throw;
            }
            throw new InvalidOperationException("The stalled context factory unexpectedly completed.");
        }
    }
}
