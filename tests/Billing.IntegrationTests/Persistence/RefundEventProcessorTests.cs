using System.Text.Json;
using Billing.Application.Payments;
using Billing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises durable, serialized refund webhook reconciliation.</summary>
[Collection("BillingSql")]
public sealed class RefundEventProcessorTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates refund processor tests using an isolated migrated database.</summary>
    /// <param name="fixture">The SQL Server fixture.</param>
    public RefundEventProcessorTests(SqlFixture fixture)
    {
        this.fixture = fixture;
    }

    /// <summary>Refreshes current state rather than applying out-of-order event payloads.</summary>
    [Fact]
    public async Task ProcessNext_UsesCurrentStateForOutOfOrderEvents()
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        var accountId = await CreateCustomerAsync(customer, clock);
        var refund = $"re_{Guid.NewGuid():N}";
        var charge = $"ch_{Guid.NewGuid():N}";
        var newer = await AddEventAsync(refund, "refund.updated", clock.Now.AddMinutes(-2), clock.Now);
        var older = await AddEventAsync(refund, "refund.created", clock.Now.AddMinutes(-1), clock.Now.AddDays(-1));
        var source = new TestSource(refund, customer, charge, "succeeded");
        var processor = new RefundEventProcessor(fixture.CreateContextFactory(), source, clock);

        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(WebhookEventProcessResult.Idle, await processor.ProcessNextAsync(CancellationToken.None));
        await using var context = fixture.CreateContext();
        var snapshot = await context.Set<RefundSnapshotRecord>().SingleAsync(item => item.Reference == refund);
        Assert.Equal(accountId, snapshot.BillingAccountId);
        Assert.Equal(customer, snapshot.CustomerReference);
        Assert.Equal(charge, snapshot.ChargeReference);
        Assert.Equal("pi_test_1", snapshot.PaymentIntentReference);
        Assert.Equal("succeeded", snapshot.Status);
        Assert.Equal("usd", snapshot.Currency);
        Assert.Equal(500, snapshot.Amount);
        Assert.Equal(older, snapshot.LastEventReference);
        Assert.Equal(2, source.Calls);
        var events = await context.Set<StripeWebhookRecord>().Where(item => item.Reference == newer || item.Reference == older).ToArrayAsync();
        Assert.All(events, item => { Assert.Equal("processed", item.ProcessingState); Assert.NotNull(item.ProcessedAt); });
        var stored = events.Single(item => item.Reference == older);
        Assert.Equal(WebhookEnqueueResult.AlreadyRecorded, await new StripeWebhookInbox(fixture.CreateContextFactory()).RecordAsync(
            new VerifiedProviderEvent(stored.Reference, stored.EventType, stored.OccurredAt, stored.Payload), CancellationToken.None));
    }

    /// <summary>Processes only supported events containing a refund object.</summary>
    /// <param name="eventType">The supported Stripe event type.</param>
    [Theory]
    [InlineData("refund.created")]
    [InlineData("refund.updated")]
    [InlineData("refund.failed")]
    [InlineData("charge.refund.updated")]
    public async Task ProcessNext_HandlesSupportedEventType(string eventType)
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        await CreateCustomerAsync(customer, clock);
        var refund = $"re_{Guid.NewGuid():N}";
        var reference = await AddEventAsync(refund, eventType, clock.Now, clock.Now);
        var processor = new RefundEventProcessor(fixture.CreateContextFactory(), new TestSource(refund, customer, "ch_test_1", "pending"), clock);

        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        await using var context = fixture.CreateContext();
        Assert.Equal("processed", (await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference)).ProcessingState);
        Assert.Equal(reference, (await context.Set<RefundSnapshotRecord>().SingleAsync(item => item.Reference == refund)).LastEventReference);
    }

    /// <summary>Rejects changed payer or charge associations without mutating an existing snapshot.</summary>
    /// <param name="changeCustomer">Whether to change the customer instead of the charge.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessNext_RejectsConflictingAssociations(bool changeCustomer)
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        var accountId = await CreateCustomerAsync(customer, clock);
        var otherCustomer = $"cus_{Guid.NewGuid():N}";
        await CreateCustomerAsync(otherCustomer, clock);
        var refund = $"re_{Guid.NewGuid():N}";
        var charge = $"ch_{Guid.NewGuid():N}";
        var firstEvent = await AddEventAsync(refund, "refund.created", clock.Now, clock.Now);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await new RefundEventProcessor(fixture.CreateContextFactory(),
            new TestSource(refund, customer, charge, "pending"), clock).ProcessNextAsync(CancellationToken.None));
        var conflictingEvent = await AddEventAsync(refund, "refund.updated", clock.Now, clock.Now);
        Assert.Equal(WebhookEventProcessResult.Failed, await new RefundEventProcessor(fixture.CreateContextFactory(),
            new TestSource(refund, changeCustomer ? otherCustomer : customer, changeCustomer ? charge : "ch_other", "succeeded"), clock)
            .ProcessNextAsync(CancellationToken.None));

        await using var context = fixture.CreateContext();
        var snapshot = await context.Set<RefundSnapshotRecord>().SingleAsync(item => item.Reference == refund);
        Assert.Equal(accountId, snapshot.BillingAccountId);
        Assert.Equal(customer, snapshot.CustomerReference);
        Assert.Equal(charge, snapshot.ChargeReference);
        Assert.Equal("pending", snapshot.Status);
        Assert.Equal(firstEvent, snapshot.LastEventReference);
        var failed = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == conflictingEvent);
        Assert.Equal("failed", failed.ProcessingState);
        Assert.Equal("invalid-data", failed.LastFailureCategory);
    }

    /// <summary>Retries until the customer association is journaled and then records the refund.</summary>
    [Fact]
    public async Task ProcessNext_WaitsForCompletedCustomer()
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        var accountId = await CreateAccountAsync();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), clock);
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, accountId, "customer-v1", CancellationToken.None);
        var refund = $"re_{Guid.NewGuid():N}";
        var reference = await AddEventAsync(refund, "refund.created", clock.Now, clock.Now);
        var processor = new RefundEventProcessor(fixture.CreateContextFactory(), new TestSource(refund, customer, "ch_test_1", "pending"), clock);

        Assert.Equal(WebhookEventProcessResult.RetryScheduled, await processor.ProcessNextAsync(CancellationToken.None));
        await using (var context = fixture.CreateContext())
        {
            Assert.Equal("customer-not-ready", (await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference)).LastFailureCategory);
            Assert.False(await context.Set<RefundSnapshotRecord>().AnyAsync(item => item.Reference == refund));
        }
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, accountId, claim.LeaseId!.Value, customer, null, CancellationToken.None));
        clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        await using var verify = fixture.CreateContext();
        Assert.Equal(accountId, (await verify.Set<RefundSnapshotRecord>().SingleAsync(item => item.Reference == refund)).BillingAccountId);
    }

    /// <summary>Does not process charge events or unknown refund events as refund objects.</summary>
    /// <param name="eventType">The unsupported event type.</param>
    [Theory]
    [InlineData("charge.refunded")]
    [InlineData("refund.unknown")]
    [InlineData("Refund.created")]
    public async Task ProcessNext_LeavesUnsupportedEventUntouched(string eventType)
    {
        var clock = new TestClock();
        var refund = $"re_{Guid.NewGuid():N}";
        var reference = await AddEventAsync(refund, eventType, clock.Now, clock.Now);
        var source = new TestSource(refund, $"cus_{Guid.NewGuid():N}", "ch_test_1", "pending");
        var processor = new RefundEventProcessor(fixture.CreateContextFactory(), source, clock);
        Assert.Equal(WebhookEventProcessResult.Idle, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(0, source.Calls);
        await using var context = fixture.CreateContext();
        var record = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference);
        Assert.Null(record.ProcessingState);
        Assert.Equal(0, record.AttemptCount);
        context.Remove(record);
        await context.SaveChangesAsync();
    }

    /// <summary>Quarantines a malformed event without contacting the provider.</summary>
    [Fact]
    public async Task ProcessNext_QuarantinesMalformedEvent()
    {
        var clock = new TestClock();
        var reference = $"evt_{Guid.NewGuid():N}";
        await using (var context = fixture.CreateContext())
        {
            context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
            {
                Reference = reference, EventType = "refund.created", OccurredAt = clock.Now, ReceivedAt = clock.Now, Payload = "{}"
            });
            await context.SaveChangesAsync();
        }
        var source = new TestSource($"re_{Guid.NewGuid():N}", $"cus_{Guid.NewGuid():N}", "ch_test_1", "pending");
        var processor = new RefundEventProcessor(fixture.CreateContextFactory(), source, clock);
        Assert.Equal(WebhookEventProcessResult.Failed, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(0, source.Calls);
        await using var verify = fixture.CreateContext();
        var record = await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference);
        Assert.Equal("failed", record.ProcessingState);
        Assert.Equal("invalid-data", record.LastFailureCategory);
    }

    private async Task<Guid> CreateCustomerAsync(string customer, TestClock clock)
    {
        var accountId = await CreateAccountAsync();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), clock);
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, accountId, "customer-v1", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, accountId, claim.LeaseId!.Value, customer, null, CancellationToken.None));
        return accountId;
    }

    private async Task<Guid> CreateAccountAsync()
    {
        var accountId = Guid.NewGuid();
        await using var context = fixture.CreateContext();
        context.BillingAccounts.Add(new BillingAccountRecord { Id = accountId, AuthorityOrganizationId = Guid.NewGuid() });
        await context.SaveChangesAsync();
        return accountId;
    }

    private async Task<string> AddEventAsync(string refund, string type, DateTimeOffset receivedAt, DateTimeOffset occurredAt)
    {
        var reference = $"evt_{Guid.NewGuid():N}";
        var payload = JsonSerializer.Serialize(new
        {
            id = reference, type, @object = "event", livemode = false,
            data = new { @object = new { id = refund, @object = "refund", status = "pending" } }
        });
        await using var context = fixture.CreateContext();
        context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
        {
            Reference = reference, EventType = type, OccurredAt = occurredAt, ReceivedAt = receivedAt, Payload = payload
        });
        await context.SaveChangesAsync();
        return reference;
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestSource(string refund, string customer, string charge, string status) : IRefundStateSource
    {
        public int Calls { get; private set; }
        public Task<ProviderRefundState> GetAsync(string reference, CancellationToken cancellationToken)
        {
            Assert.Equal(refund, reference);
            Calls++;
            return Task.FromResult(new ProviderRefundState(refund, customer, charge, "pi_test_1", status, "usd", 500,
                DateTimeOffset.FromUnixTimeSeconds(1700000000)));
        }
    }
}
