using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Billing.Infrastructure.Persistence;

/// <summary>Creates the Billing context for explicit EF Core migration commands.</summary>
public sealed class BillingDesignTimeDbContextFactory : IDesignTimeDbContextFactory<BillingDbContext>
{
    /// <summary>Creates the design-time context from the migration connection environment variable.</summary>
    /// <param name="args">The design-time command arguments.</param>
    /// <returns>The configured context.</returns>
    /// <exception cref="InvalidOperationException">The migration connection is missing.</exception>
    public BillingDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("BILLING_MIGRATIONS_CONNECTION");
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("Set BILLING_MIGRATIONS_CONNECTION for EF Core migration commands.");

        var options = new DbContextOptionsBuilder<BillingDbContext>().UseSqlServer(connection).Options;
        return new BillingDbContext(options);
    }
}
