using Billing.Application.Payments;
using Billing.Infrastructure.Persistence;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises payer-scoped SQL dispute snapshot pagination.</summary>
[Collection("BillingSql")]
public sealed class DisputeSnapshotReaderTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates dispute reader tests using an isolated migrated database.</summary>
    /// <param name="fixture">The SQL Server fixture.</param>
    public DisputeSnapshotReaderTests(SqlFixture fixture) => this.fixture = fixture;

    /// <summary>Pages deterministically without returning another payer's or customer's snapshots.</summary>
    [Fact]
    public async Task List_PaginatesOnlyMatchingPayerAndCustomer()
    {
        var accountId = Guid.NewGuid();
        var otherAccount = Guid.NewGuid();
        var customer = $"cus_{Guid.NewGuid():N}";
        var prefix = $"du_{Guid.NewGuid():N}_";
        var eventId = $"evt_{Guid.NewGuid():N}";
        var now = DateTimeOffset.UtcNow;
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.Add(new BillingAccountRecord { Id = accountId, AuthorityOrganizationId = Guid.NewGuid() });
            context.BillingAccounts.Add(new BillingAccountRecord { Id = otherAccount, AuthorityOrganizationId = Guid.NewGuid() });
            context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
            {
                Reference = eventId, EventType = "charge.dispute.created", OccurredAt = now, ReceivedAt = now, Payload = "{}",
                ProcessingState = "processed", ProcessedAt = now
            });
            for (var index = 0; index < 26; index++)
            {
                var snapshot = Snapshot($"{prefix}{index:D2}", accountId, customer, eventId, now);
                if (index == 25)
                    snapshot.EvidenceDueUnixSeconds = null;
                context.Set<DisputeSnapshotRecord>().Add(snapshot);
            }
            context.Set<DisputeSnapshotRecord>().Add(Snapshot($"{prefix}other", otherAccount, customer, eventId, now));
            context.Set<DisputeSnapshotRecord>().Add(Snapshot($"{prefix}wrong", accountId, "cus_wrong", eventId, now));
            await context.SaveChangesAsync();
        }
        var reader = new DisputeSnapshotReader(fixture.CreateContextFactory());
        var first = await reader.ListAsync(accountId, customer, null, CancellationToken.None);
        Assert.Equal(25, first.Disputes.Count);
        Assert.Equal($"{prefix}00", first.Disputes[0].Reference);
        Assert.Equal($"{prefix}24", first.NextCursor);
        Assert.All(first.Disputes, item => { Assert.Equal("needs_response", item.Status); Assert.Equal(500, item.Amount); Assert.Equal(0, item.EvidenceDueUnixSeconds); });
        var second = await reader.ListAsync(accountId, customer, first.NextCursor, CancellationToken.None);
        var last = Assert.Single(second.Disputes);
        Assert.Equal($"{prefix}25", last.Reference);
        Assert.Null(last.EvidenceDueUnixSeconds);
        Assert.Null(second.NextCursor);
        var other = await reader.ListAsync(otherAccount, customer, null, CancellationToken.None);
        Assert.Equal($"{prefix}other", Assert.Single(other.Disputes).Reference);
        var none = await reader.ListAsync(accountId, "cus_absent", null, CancellationToken.None);
        Assert.Empty(none.Disputes);
        await Assert.ThrowsAsync<ArgumentException>(() => reader.ListAsync(accountId, customer, "re_bad", CancellationToken.None));
    }

    private static DisputeSnapshotRecord Snapshot(string reference, Guid accountId, string customer, string eventId, DateTimeOffset now) => new()
    {
        Reference = reference, BillingAccountId = accountId, CustomerReference = customer, ChargeReference = "ch_test_1",
        PaymentIntentReference = "pi_test_1", Status = "needs_response", Currency = "usd", Amount = 500,
        CreatedAt = now, EvidenceDueUnixSeconds = 0, RefreshedAt = now, LastEventReference = eventId
    };
}
