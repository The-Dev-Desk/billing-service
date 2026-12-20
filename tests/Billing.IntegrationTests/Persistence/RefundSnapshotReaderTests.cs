using Billing.Application.Payments;
using Billing.Infrastructure.Persistence;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises payer-scoped SQL refund snapshot pagination.</summary>
[Collection("BillingSql")]
public sealed class RefundSnapshotReaderTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates refund reader tests using an isolated migrated database.</summary>
    /// <param name="fixture">The SQL Server fixture.</param>
    public RefundSnapshotReaderTests(SqlFixture fixture)
    {
        this.fixture = fixture;
    }

    /// <summary>Pages deterministically without returning another payer's or customer's snapshots.</summary>
    [Fact]
    public async Task List_PaginatesOnlyMatchingPayerAndCustomer()
    {
        var accountId = Guid.NewGuid();
        var otherAccount = Guid.NewGuid();
        var customer = $"cus_{Guid.NewGuid():N}";
        var prefix = $"re_{Guid.NewGuid():N}_";
        var eventId = $"evt_{Guid.NewGuid():N}";
        var now = DateTimeOffset.UtcNow;
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.Add(new BillingAccountRecord { Id = accountId, AuthorityOrganizationId = Guid.NewGuid() });
            context.BillingAccounts.Add(new BillingAccountRecord { Id = otherAccount, AuthorityOrganizationId = Guid.NewGuid() });
            context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
            {
                Reference = eventId, EventType = "refund.created", OccurredAt = now, ReceivedAt = now, Payload = "{}",
                ProcessingState = "processed", ProcessedAt = now
            });
            for (var index = 0; index < 26; index++)
                context.Set<RefundSnapshotRecord>().Add(Snapshot($"{prefix}{index:D2}", accountId, customer, eventId, now));
            context.Set<RefundSnapshotRecord>().Add(Snapshot($"{prefix}other", otherAccount, customer, eventId, now));
            context.Set<RefundSnapshotRecord>().Add(Snapshot($"{prefix}wrong", accountId, "cus_wrong", eventId, now));
            await context.SaveChangesAsync();
        }
        var reader = new RefundSnapshotReader(fixture.CreateContextFactory());

        var first = await reader.ListAsync(accountId, customer, null, CancellationToken.None);
        Assert.Equal(25, first.Refunds.Count);
        Assert.Equal($"{prefix}00", first.Refunds[0].Reference);
        Assert.Equal($"{prefix}24", first.NextCursor);
        Assert.All(first.Refunds, item => { Assert.Equal("succeeded", item.Status); Assert.Equal(500, item.Amount); });
        var second = await reader.ListAsync(accountId, customer, first.NextCursor, CancellationToken.None);
        Assert.Equal($"{prefix}25", Assert.Single(second.Refunds).Reference);
        Assert.Null(second.NextCursor);
        var other = await reader.ListAsync(otherAccount, customer, null, CancellationToken.None);
        Assert.Equal($"{prefix}other", Assert.Single(other.Refunds).Reference);
        var none = await reader.ListAsync(accountId, "cus_absent", null, CancellationToken.None);
        Assert.Empty(none.Refunds);
        await Assert.ThrowsAsync<ArgumentException>(() => reader.ListAsync(accountId, customer, "pi_bad", CancellationToken.None));
    }

    private static RefundSnapshotRecord Snapshot(string reference, Guid accountId, string customer, string eventId, DateTimeOffset now) => new()
    {
        Reference = reference, BillingAccountId = accountId, CustomerReference = customer, ChargeReference = "ch_test_1",
        PaymentIntentReference = "pi_test_1", Status = "succeeded", Currency = "usd", Amount = 500,
        CreatedAt = now, RefreshedAt = now, LastEventReference = eventId
    };
}
