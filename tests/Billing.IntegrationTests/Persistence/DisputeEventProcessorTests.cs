using System.Text.Json;
using Billing.Application.Payments;
using Billing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises durable dispute reconciliation.</summary>
[Collection("BillingSql")]
public sealed class DisputeEventProcessorTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates dispute tests with an isolated migrated database.</summary>
    /// <param name="fixture">The database fixture.</param>
    public DisputeEventProcessorTests(SqlFixture fixture) => this.fixture = fixture;

    /// <summary>Processes supported dispute events and preserves each deadline representation.</summary>
    /// <param name="type">The Stripe event type.</param>
    /// <param name="due">The evidence deadline in Unix seconds.</param>
    [Theory]
    [InlineData("charge.dispute.created", null)]
    [InlineData("charge.dispute.updated", 0L)]
    [InlineData("charge.dispute.closed", 1701000000L)]
    [InlineData("charge.dispute.funds_withdrawn", null)]
    [InlineData("charge.dispute.funds_reinstated", 0L)]
    public async Task ProcessNext_RecordsSupportedEvents(string type, long? due)
    {
        var account = Guid.NewGuid();
        var customer = $"cus_{Guid.NewGuid():N}";
        var dispute = $"du_{Guid.NewGuid():N}";
        var eventId = $"evt_{Guid.NewGuid():N}";
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.Add(new BillingAccountRecord { Id = account, AuthorityOrganizationId = Guid.NewGuid() });
            await context.SaveChangesAsync();
        }
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), TimeProvider.System);
        var claim = await journal.ClaimAsync(account, ExternalOperationKind.Customer, account, "customer-v1", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(account, ExternalOperationKind.Customer, account, claim.LeaseId!.Value, customer, null, CancellationToken.None));
        await AddEventAsync(eventId, type, dispute);
        var state = new ProviderDisputeState(dispute, customer, "ch_test_1", "pi_test_1", "needs_response", "eur", 500,
            DateTimeOffset.FromUnixTimeSeconds(1700000000), due);
        var processor = new DisputeEventProcessor(fixture.CreateContextFactory(), new TestSource(state), TimeProvider.System);

        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        await using var verify = fixture.CreateContext();
        var snapshot = await verify.Set<DisputeSnapshotRecord>().SingleAsync(item => item.Reference == dispute);
        Assert.Equal(account, snapshot.BillingAccountId);
        Assert.Equal(due, snapshot.EvidenceDueUnixSeconds);
        Assert.Equal("eur", snapshot.Currency);
        Assert.Equal(eventId, snapshot.LastEventReference);
        Assert.Equal("processed", (await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == eventId)).ProcessingState);
        var page = await new DisputeSnapshotReader(fixture.CreateContextFactory()).ListAsync(account, customer, null, CancellationToken.None);
        var item = Assert.Single(page.Disputes);
        Assert.Equal(dispute, item.Reference);
        Assert.Equal(due, item.EvidenceDueUnixSeconds);
        Assert.Null(page.NextCursor);
    }

    /// <summary>Retries until the customer journal is complete and refreshes current state for later events.</summary>
    [Fact]
    public async Task ProcessNext_RetriesCustomerAndRejectsChangedCharge()
    {
        var account = Guid.NewGuid();
        var customer = $"cus_{Guid.NewGuid():N}";
        var dispute = $"du_{Guid.NewGuid():N}";
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.Add(new BillingAccountRecord { Id = account, AuthorityOrganizationId = Guid.NewGuid() });
            await context.SaveChangesAsync();
        }
        var clock = new TestClock();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), clock);
        var claim = await journal.ClaimAsync(account, ExternalOperationKind.Customer, account, "customer-v1", CancellationToken.None);
        var first = $"evt_{Guid.NewGuid():N}";
        await AddEventAsync(first, "charge.dispute.updated", dispute);
        var state = new ProviderDisputeState(dispute, customer, "ch_test_1", "pi_test_1", "needs_response", "usd", 500,
            DateTimeOffset.FromUnixTimeSeconds(1700000000), null);
        var source = new TestSource(state);
        var processor = new DisputeEventProcessor(fixture.CreateContextFactory(), source, clock);
        Assert.Equal(WebhookEventProcessResult.RetryScheduled, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.True(await journal.CompleteAsync(account, ExternalOperationKind.Customer, account, claim.LeaseId!.Value, customer, null, CancellationToken.None));
        clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        var second = $"evt_{Guid.NewGuid():N}";
        await AddEventAsync(second, "charge.dispute.created", dispute);
        source.State = state with { Status = "won", EvidenceDueUnixSeconds = 0 };
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        var conflict = $"evt_{Guid.NewGuid():N}";
        await AddEventAsync(conflict, "charge.dispute.updated", dispute);
        source.State = state with { ChargeReference = "ch_other" };
        Assert.Equal(WebhookEventProcessResult.Failed, await processor.ProcessNextAsync(CancellationToken.None));
        await using var verify = fixture.CreateContext();
        var snapshot = await verify.Set<DisputeSnapshotRecord>().SingleAsync(item => item.Reference == dispute);
        Assert.Equal("won", snapshot.Status);
        Assert.Equal(0, snapshot.EvidenceDueUnixSeconds);
        Assert.Equal(second, snapshot.LastEventReference);
        Assert.Equal("invalid-data", (await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == conflict)).LastFailureCategory);
    }

    /// <summary>Quarantines invalid event envelopes before consulting the provider.</summary>
    [Fact]
    public async Task ProcessNext_RejectsMalformedEvent()
    {
        var reference = $"evt_{Guid.NewGuid():N}";
        await using (var context = fixture.CreateContext())
        {
            context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
            {
                Reference = reference, EventType = "charge.dispute.created", OccurredAt = DateTimeOffset.UtcNow,
                ReceivedAt = DateTimeOffset.UtcNow, Payload = "{}"
            });
            await context.SaveChangesAsync();
        }
        var processor = new DisputeEventProcessor(fixture.CreateContextFactory(), new RejectingSource(), TimeProvider.System);
        Assert.Equal(WebhookEventProcessResult.Failed, await processor.ProcessNextAsync(CancellationToken.None));
        await using var verify = fixture.CreateContext();
        Assert.Equal("invalid-data", (await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference)).LastFailureCategory);
    }

    private async Task AddEventAsync(string reference, string type, string dispute)
    {
        var now = DateTimeOffset.UtcNow;
        await using var context = fixture.CreateContext();
        context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
        {
            Reference = reference, EventType = type, OccurredAt = now, ReceivedAt = now,
            Payload = JsonSerializer.Serialize(new { id = reference, type, @object = "event", livemode = false,
                data = new { @object = new { id = dispute, @object = "dispute" } } })
        });
        await context.SaveChangesAsync();
    }

    private sealed class TestSource(ProviderDisputeState state) : IDisputeStateSource
    {
        public ProviderDisputeState State { get; set; } = state;

        public Task<ProviderDisputeState> GetAsync(string reference, CancellationToken cancellationToken)
        {
            Assert.Equal(State.Reference, reference);
            return Task.FromResult(State);
        }
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RejectingSource : IDisputeStateSource
    {
        public Task<ProviderDisputeState> GetAsync(string reference, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Malformed events must not call the provider.");
    }
}
