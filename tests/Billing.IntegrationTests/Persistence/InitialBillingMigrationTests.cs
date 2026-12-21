using Billing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Verifies the initial Billing database schema.</summary>
[Collection("BillingSql")]
public sealed class InitialBillingMigrationTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates migration tests using the isolated SQL Server fixture.</summary>
    /// <param name="fixture">The migrated SQL Server fixture.</param>
    public InitialBillingMigrationTests(SqlFixture fixture)
    {
        this.fixture = fixture;
    }

    /// <summary>Creates active projections without the unused Stripe snapshots.</summary>
    [Fact]
    public async Task InitialMigration_CreatesOnlySupportedProjections()
    {
        await using var context = fixture.CreateContext();
        Assert.EndsWith("_InitialBilling", Assert.Single(await context.Database.GetAppliedMigrationsAsync()), StringComparison.Ordinal);
        await context.Database.OpenConnectionAsync();
        try
        {
            await using var command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = """
                SELECT
                    OBJECT_ID(N'dbo.SubscriptionSnapshots', N'U'),
                    OBJECT_ID(N'dbo.InvoiceSnapshots', N'U'),
                    OBJECT_ID(N'dbo.PaymentIntentSnapshots', N'U'),
                    OBJECT_ID(N'dbo.RefundSnapshots', N'U'),
                    OBJECT_ID(N'dbo.DisputeSnapshots', N'U'),
                    OBJECT_ID(N'dbo.CheckoutCompletions', N'U');
                """;
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.True(reader.IsDBNull(0));
            Assert.True(reader.IsDBNull(1));
            Assert.True(reader.IsDBNull(2));
            Assert.False(reader.IsDBNull(3));
            Assert.False(reader.IsDBNull(4));
            Assert.False(reader.IsDBNull(5));
        }
        finally
        {
            await context.Database.CloseConnectionAsync();
        }
    }
}
