using Billing.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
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
        var migrations = (await context.Database.GetAppliedMigrationsAsync()).ToArray();
        Assert.Equal(6, migrations.Length);
        Assert.EndsWith("_InitialBilling", migrations[0], StringComparison.Ordinal);
        Assert.EndsWith("_AddSeatAssignments", migrations[1], StringComparison.Ordinal);
        Assert.EndsWith("_BindSeatMembership", migrations[2], StringComparison.Ordinal);
        Assert.EndsWith("_FenceSeatReconciliation", migrations[3], StringComparison.Ordinal);
        Assert.EndsWith("_IndexStripeRequestCorrelation", migrations[4], StringComparison.Ordinal);
        Assert.EndsWith("_AddWebhookRecoveryAudit", migrations[5], StringComparison.Ordinal);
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
                    OBJECT_ID(N'dbo.CheckoutCompletions', N'U'),
                    OBJECT_ID(N'dbo.SeatAssignments', N'U'),
                    OBJECT_ID(N'dbo.StripeWebhookRecoveryAudits', N'U');
                """;
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.True(reader.IsDBNull(0));
            Assert.True(reader.IsDBNull(1));
            Assert.True(reader.IsDBNull(2));
            Assert.False(reader.IsDBNull(3));
            Assert.False(reader.IsDBNull(4));
            Assert.False(reader.IsDBNull(5));
            Assert.False(reader.IsDBNull(6));
            Assert.False(reader.IsDBNull(7));
        }
        finally
        {
            await context.Database.CloseConnectionAsync();
        }
    }

    /// <summary>Indexes previously stored event request keys while retaining invalid and unrelated payloads.</summary>
    [Fact]
    public async Task CorrelationMigration_PreservesExistingInboxEvents()
    {
        var connection = new SqlConnectionStringBuilder(fixture.ConnectionString)
        {
            InitialCatalog = $"BillingCorrelation{Guid.NewGuid():N}"
        }.ConnectionString;
        var options = new DbContextOptionsBuilder<BillingDbContext>().UseSqlServer(connection).Options;
        await using var context = new BillingDbContext(options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync("20261221083334_FenceSeatReconciliation");
        var now = DateTimeOffset.UtcNow;
        var expectedKey = $"billing:subscription-change:{Guid.NewGuid():N}:{Guid.NewGuid():N}";
        var payload = System.Text.Json.JsonSerializer.Serialize(new { request = new { idempotency_key = expectedKey } });
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO [StripeWebhookEvents] ([Reference], [EventType], [OccurredAt], [ReceivedAt], [Payload], [AttemptCount])
            VALUES ({"evt_existing"}, {"invoice.created"}, {now}, {now}, {payload}, {0}),
                   ({"evt_invalid"}, {"invoice.created"}, {now}, {now}, {"not-json"}, {0}),
                   ({"evt_unrelated"}, {"invoice.created"}, {now}, {now}, {"{}"}, {0})
            """);

        await migrator.MigrateAsync();
        var events = await context.Set<StripeWebhookRecord>().OrderBy(item => item.Reference).ToListAsync();
        Assert.Equal(3, events.Count);
        Assert.Equal(expectedKey, events.Single(item => item.Reference == "evt_existing").RequestIdempotencyKey);
        Assert.Null(events.Single(item => item.Reference == "evt_invalid").RequestIdempotencyKey);
        Assert.Null(events.Single(item => item.Reference == "evt_unrelated").RequestIdempotencyKey);
        Assert.Equal("not-json", events.Single(item => item.Reference == "evt_invalid").Payload);
        Assert.Single(await context.Set<StripeWebhookRecord>().Where(item => item.RequestIdempotencyKey == expectedKey).ToListAsync());
    }

    /// <summary>Upgrades an existing inbox without changing previously failed events.</summary>
    [Fact]
    public async Task RecoveryAuditMigration_PreservesExistingInbox()
    {
        var connection = new SqlConnectionStringBuilder(fixture.ConnectionString)
        {
            InitialCatalog = $"BillingRecovery{Guid.NewGuid():N}"
        }.ConnectionString;
        var options = new DbContextOptionsBuilder<BillingDbContext>().UseSqlServer(connection).Options;
        await using var context = new BillingDbContext(options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync("20261221060520_AddSeatAssignments");
        var now = DateTimeOffset.UtcNow;
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO [StripeWebhookEvents] ([Reference], [EventType], [OccurredAt], [ReceivedAt], [Payload], [ProcessingState], [AttemptCount], [LastFailureCategory])
            VALUES ({"evt_existing"}, {"refund.created"}, {now}, {now}, {"{}"}, {"failed"}, {5}, {"provider-unavailable"})
            """);
        await migrator.MigrateAsync();
        var record = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == "evt_existing");
        Assert.Equal("failed", record.ProcessingState);
        Assert.Equal(5, record.AttemptCount);
        Assert.Equal("provider-unavailable", record.LastFailureCategory);
        Assert.Empty(await context.Set<StripeWebhookRecoveryAuditRecord>().ToListAsync());
    }
}
