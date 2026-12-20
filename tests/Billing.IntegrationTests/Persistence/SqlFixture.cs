using Billing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Testcontainers.MsSql;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Provides an isolated, migrated SQL Server database for integration tests.</summary>
public sealed class SqlFixture : IAsyncLifetime
{
    private const string Image = "mcr.microsoft.com/mssql/server:2022-latest@sha256:aa8b3d8c1fcfbc2613c30c9f47df4cdb83cca7d1af3793809be23d9268dc8aff";
    private readonly MsSqlContainer container = new MsSqlBuilder(Image)
        .WithDatabase("BillingIntegration")
        .WithPassword($"Test-A1!{Guid.NewGuid():N}")
        .Build();

    /// <summary>Gets the test database connection string.</summary>
    internal string ConnectionString => container.GetConnectionString();

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        await container.StartAsync();
        await using var context = CreateContext();
        await context.Database.MigrateAsync();
    }

    /// <summary>Creates a context against the isolated test database.</summary>
    /// <returns>A new context owned by the caller.</returns>
    internal BillingDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<BillingDbContext>()
            .UseSqlServer(container.GetConnectionString()).Options;
        return new BillingDbContext(options);
    }

    /// <summary>Creates a context factory against the isolated test database.</summary>
    /// <returns>A factory for test contexts.</returns>
    internal IDbContextFactory<BillingDbContext> CreateContextFactory()
    {
        var options = new DbContextOptionsBuilder<BillingDbContext>()
            .UseSqlServer(container.GetConnectionString()).Options;
        return new PooledDbContextFactory<BillingDbContext>(options);
    }

    /// <inheritdoc />
    public async Task DisposeAsync() => await container.DisposeAsync();
}
