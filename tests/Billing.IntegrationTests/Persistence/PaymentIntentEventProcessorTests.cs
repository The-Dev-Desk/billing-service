using System.Text.Json;
using Billing.Application.Payments;
using Billing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises durable, serialized payment intent webhook reconciliation.</summary>
[Collection("BillingSql")]
public sealed class PaymentIntentEventProcessorTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates processor tests using an isolated migrated database.</summary>
    /// <param name="fixture">The SQL Server fixture.</param>
    public PaymentIntentEventProcessorTests(SqlFixture fixture)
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
        var intent = $"pi_{Guid.NewGuid():N}";
        var newer = await AddEventAsync(intent, "payment_intent.succeeded", clock.Now.AddMinutes(-2), clock.Now);
        var older = await AddEventAsync(intent, "payment_intent.payment_failed", clock.Now.AddMinutes(-1), clock.Now.AddDays(-1));
        var source = new TestSource(intent, customer, "succeeded");
        var processor = new PaymentIntentEventProcessor(fixture.CreateContextFactory(), source, clock);

        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(WebhookEventProcessResult.Idle, await processor.ProcessNextAsync(CancellationToken.None));
        await using var context = fixture.CreateContext();
        var snapshot = await context.Set<PaymentIntentSnapshotRecord>().SingleAsync(item => item.Reference == intent);
        Assert.Equal(accountId, snapshot.BillingAccountId);
        Assert.Equal(customer, snapshot.CustomerReference);
        Assert.Equal("succeeded", snapshot.Status);
        Assert.Equal("usd", snapshot.Currency);
        Assert.Equal(1500, snapshot.Amount);
        Assert.Equal(1500, snapshot.AmountReceived);
        Assert.Equal(older, snapshot.LastEventReference);
        Assert.Equal(2, source.Calls);
        var events = await context.Set<StripeWebhookRecord>().Where(item => item.Reference == newer || item.Reference == older).ToArrayAsync();
        Assert.All(events, item => { Assert.Equal("processed", item.ProcessingState); Assert.NotNull(item.ProcessedAt); });
        var stored = events.Single(item => item.Reference == older);
        Assert.Equal(WebhookEnqueueResult.AlreadyRecorded, await new StripeWebhookInbox(fixture.CreateContextFactory()).RecordAsync(
            new VerifiedProviderEvent(stored.Reference, stored.EventType, stored.OccurredAt, stored.Payload), CancellationToken.None));
    }

    /// <summary>Processes the supported current-payment-intent event types.</summary>
    /// <param name="eventType">The supported Stripe event type.</param>
    [Theory]
    [InlineData("payment_intent.amount_capturable_updated")]
    [InlineData("payment_intent.canceled")]
    [InlineData("payment_intent.created")]
    [InlineData("payment_intent.partially_funded")]
    [InlineData("payment_intent.payment_failed")]
    [InlineData("payment_intent.processing")]
    [InlineData("payment_intent.requires_action")]
    [InlineData("payment_intent.succeeded")]
    public async Task ProcessNext_HandlesSupportedEventType(string eventType)
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        await CreateCustomerAsync(customer, clock);
        var intent = $"pi_{Guid.NewGuid():N}";
        var reference = await AddEventAsync(intent, eventType, clock.Now, clock.Now);
        var processor = new PaymentIntentEventProcessor(fixture.CreateContextFactory(), new TestSource(intent, customer, "processing"), clock);

        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        await using var context = fixture.CreateContext();
        Assert.Equal("processed", (await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference)).ProcessingState);
        Assert.Equal(reference, (await context.Set<PaymentIntentSnapshotRecord>().SingleAsync(item => item.Reference == intent)).LastEventReference);
    }

    /// <summary>Does not transfer an existing payment intent snapshot between payers.</summary>
    [Fact]
    public async Task ProcessNext_RejectsConflictingPayer()
    {
        var clock = new TestClock();
        var firstCustomer = $"cus_{Guid.NewGuid():N}";
        var accountId = await CreateCustomerAsync(firstCustomer, clock);
        var secondCustomer = $"cus_{Guid.NewGuid():N}";
        await CreateCustomerAsync(secondCustomer, clock);
        var intent = $"pi_{Guid.NewGuid():N}";
        var originalEvent = await AddEventAsync(intent, "payment_intent.created", clock.Now, clock.Now);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await new PaymentIntentEventProcessor(fixture.CreateContextFactory(),
            new TestSource(intent, firstCustomer, "processing"), clock).ProcessNextAsync(CancellationToken.None));
        var conflictingEvent = await AddEventAsync(intent, "payment_intent.succeeded", clock.Now, clock.Now);
        Assert.Equal(WebhookEventProcessResult.Failed, await new PaymentIntentEventProcessor(fixture.CreateContextFactory(),
            new TestSource(intent, secondCustomer, "succeeded"), clock).ProcessNextAsync(CancellationToken.None));

        await using var context = fixture.CreateContext();
        var snapshot = await context.Set<PaymentIntentSnapshotRecord>().SingleAsync(item => item.Reference == intent);
        Assert.Equal(accountId, snapshot.BillingAccountId);
        Assert.Equal(firstCustomer, snapshot.CustomerReference);
        Assert.Equal("processing", snapshot.Status);
        Assert.Equal(originalEvent, snapshot.LastEventReference);
        var failed = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == conflictingEvent);
        Assert.Equal("failed", failed.ProcessingState);
        Assert.Equal("invalid-data", failed.LastFailureCategory);
    }

    /// <summary>Retries until the customer association is journaled and then records the snapshot.</summary>
    [Fact]
    public async Task ProcessNext_WaitsForCompletedCustomer()
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        var accountId = await CreateAccountAsync();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), clock);
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, accountId, "customer-v1", CancellationToken.None);
        var intent = $"pi_{Guid.NewGuid():N}";
        var reference = await AddEventAsync(intent, "payment_intent.succeeded", clock.Now, clock.Now);
        var processor = new PaymentIntentEventProcessor(fixture.CreateContextFactory(), new TestSource(intent, customer, "succeeded"), clock);

        Assert.Equal(WebhookEventProcessResult.RetryScheduled, await processor.ProcessNextAsync(CancellationToken.None));
        await using (var context = fixture.CreateContext())
        {
            Assert.Equal("customer-not-ready", (await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference)).LastFailureCategory);
            Assert.False(await context.Set<PaymentIntentSnapshotRecord>().AnyAsync(item => item.Reference == intent));
        }
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, accountId, claim.LeaseId!.Value, customer, null, CancellationToken.None));
        clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        await using var verify = fixture.CreateContext();
        Assert.Equal(accountId, (await verify.Set<PaymentIntentSnapshotRecord>().SingleAsync(item => item.Reference == intent)).BillingAccountId);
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
                Reference = reference, EventType = "payment_intent.succeeded", OccurredAt = clock.Now, ReceivedAt = clock.Now, Payload = "{}"
            });
            await context.SaveChangesAsync();
        }
        var source = new TestSource($"pi_{Guid.NewGuid():N}", $"cus_{Guid.NewGuid():N}", "succeeded");
        var processor = new PaymentIntentEventProcessor(fixture.CreateContextFactory(), source, clock);
        Assert.Equal(WebhookEventProcessResult.Failed, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(0, source.Calls);
        await using var verify = fixture.CreateContext();
        var record = await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference);
        Assert.Equal("failed", record.ProcessingState);
        Assert.Equal("invalid-data", record.LastFailureCategory);
    }

    /// <summary>Schedules transient provider failures without creating a partial snapshot.</summary>
    [Fact]
    public async Task ProcessNext_RetriesProviderFailure()
    {
        var clock = new TestClock();
        var intent = $"pi_{Guid.NewGuid():N}";
        var reference = await AddEventAsync(intent, "payment_intent.succeeded", clock.Now, clock.Now);
        var processor = new PaymentIntentEventProcessor(fixture.CreateContextFactory(), new FailingSource(), clock);
        Assert.Equal(WebhookEventProcessResult.RetryScheduled, await processor.ProcessNextAsync(CancellationToken.None));
        await using var context = fixture.CreateContext();
        var record = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference);
        Assert.Equal("provider-unavailable", record.LastFailureCategory);
        Assert.Equal(clock.Now.AddSeconds(30), record.NextAttemptAt);
        Assert.Null(record.ProcessingState);
        Assert.False(await context.Set<PaymentIntentSnapshotRecord>().AnyAsync(item => item.Reference == intent));
        context.Remove(record);
        await context.SaveChangesAsync();
    }

    /// <summary>Leaves unsupported payment-intent events unprocessed.</summary>
    [Fact]
    public async Task ProcessNext_LeavesUnsupportedEventUntouched()
    {
        var clock = new TestClock();
        var intent = $"pi_{Guid.NewGuid():N}";
        var reference = await AddEventAsync(intent, "payment_intent.unknown", clock.Now, clock.Now);
        var source = new TestSource(intent, $"cus_{Guid.NewGuid():N}", "succeeded");
        var processor = new PaymentIntentEventProcessor(fixture.CreateContextFactory(), source, clock);
        Assert.Equal(WebhookEventProcessResult.Idle, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(0, source.Calls);
        await using var context = fixture.CreateContext();
        var record = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference);
        Assert.Null(record.ProcessingState);
        Assert.Equal(0, record.AttemptCount);
        context.Remove(record);
        await context.SaveChangesAsync();
    }

    private async Task<Guid> CreateCustomerAsync(string customer, TestClock clock)
    {
        var accountId = await CreateAccountAsync();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), clock);
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, accountId, "customer-v1", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, accountId, claim.LeaseId!.Value, customer, null, CancellationToken.None));
        return accountId;
    }

    private sealed class FailingSource : IPaymentIntentStateSource
    {
        public Task<ProviderPaymentIntentState> GetAsync(string reference, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Simulated provider failure.");
    }

    private async Task<Guid> CreateAccountAsync()
    {
        var accountId = Guid.NewGuid();
        await using var context = fixture.CreateContext();
        context.BillingAccounts.Add(new BillingAccountRecord { Id = accountId, AuthorityOrganizationId = Guid.NewGuid() });
        await context.SaveChangesAsync();
        return accountId;
    }

    private async Task<string> AddEventAsync(string intent, string type, DateTimeOffset receivedAt, DateTimeOffset occurredAt)
    {
        var reference = $"evt_{Guid.NewGuid():N}";
        var payload = JsonSerializer.Serialize(new
        {
            id = reference, type, @object = "event", livemode = false,
            data = new { @object = new { id = intent, @object = "payment_intent", status = "requires_payment_method" } }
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

    private sealed class TestSource(string intent, string customer, string status) : IPaymentIntentStateSource
    {
        public int Calls { get; private set; }
        public Task<ProviderPaymentIntentState> GetAsync(string reference, CancellationToken cancellationToken)
        {
            Assert.Equal(intent, reference);
            Calls++;
            return Task.FromResult(new ProviderPaymentIntentState(customer, new PaymentIntentView(intent, status, "usd", 1500, 1500,
                DateTimeOffset.FromUnixTimeSeconds(1700000000))));
        }
    }
}
