using System.Text.Json;
using Billing.Application.Payments;
using Billing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises durable, serialized invoice webhook reconciliation.</summary>
[Collection("BillingSql")]
public sealed class InvoiceEventProcessorTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates invoice processor tests using an isolated migrated database.</summary>
    /// <param name="fixture">The SQL Server fixture.</param>
    public InvoiceEventProcessorTests(SqlFixture fixture)
    {
        this.fixture = fixture;
    }

    /// <summary>Refreshes current invoice state rather than applying out-of-order event payloads.</summary>
    [Fact]
    public async Task ProcessNext_UsesCurrentStateForOutOfOrderEvents()
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        var accountId = await CreateCompletedCustomerAsync(customer, clock);
        var invoice = $"in_{Guid.NewGuid():N}";
        var newer = await AddEventAsync(invoice, "invoice.paid", clock.Now, clock.Now.AddMinutes(-2));
        var older = await AddEventAsync(invoice, "invoice.payment_failed", clock.Now.AddDays(-1), clock.Now.AddMinutes(-1));
        var source = new TestSource(invoice, customer, "paid");
        var processor = new InvoiceEventProcessor(fixture.CreateContextFactory(), source, clock);

        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(WebhookEventProcessResult.Idle, await processor.ProcessNextAsync(CancellationToken.None));
        await using var context = fixture.CreateContext();
        var snapshot = await context.Set<InvoiceSnapshotRecord>().SingleAsync(item => item.Reference == invoice);
        Assert.Equal(accountId, snapshot.BillingAccountId);
        Assert.Equal(customer, snapshot.CustomerReference);
        Assert.Equal("paid", snapshot.Status);
        Assert.Equal("usd", snapshot.Currency);
        Assert.Equal(1500, snapshot.AmountDue);
        Assert.Equal(1500, snapshot.AmountPaid);
        Assert.Equal(older, snapshot.LastEventReference);
        Assert.Equal(2, source.Calls);
        var events = await context.Set<StripeWebhookRecord>().Where(item => item.Reference == newer || item.Reference == older).ToArrayAsync();
        Assert.All(events, item => { Assert.Equal("processed", item.ProcessingState); Assert.NotNull(item.ProcessedAt); });
        var stored = events.Single(item => item.Reference == older);
        Assert.Equal(WebhookEnqueueResult.AlreadyRecorded, await new StripeWebhookInbox(fixture.CreateContextFactory()).RecordAsync(
            new VerifiedProviderEvent(stored.Reference, stored.EventType, stored.OccurredAt, stored.Payload), CancellationToken.None));
        Assert.Equal(WebhookEventProcessResult.Idle, await processor.ProcessNextAsync(CancellationToken.None));
    }

    /// <summary>Processes only the explicitly supported current-invoice event types.</summary>
    /// <param name="eventType">The supported Stripe event type.</param>
    [Theory]
    [InlineData("invoice.created")]
    [InlineData("invoice.updated")]
    [InlineData("invoice.finalized")]
    [InlineData("invoice.finalization_failed")]
    [InlineData("invoice.paid")]
    [InlineData("invoice.payment_succeeded")]
    [InlineData("invoice.payment_failed")]
    [InlineData("invoice.payment_action_required")]
    [InlineData("invoice.voided")]
    [InlineData("invoice.marked_uncollectible")]
    public async Task ProcessNext_HandlesSupportedEventType(string eventType)
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        await CreateCompletedCustomerAsync(customer, clock);
        var invoice = $"in_{Guid.NewGuid():N}";
        var reference = await AddEventAsync(invoice, eventType, clock.Now, clock.Now);
        var processor = new InvoiceEventProcessor(fixture.CreateContextFactory(), new TestSource(invoice, customer, "open"), clock);

        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        await using var context = fixture.CreateContext();
        Assert.Equal("processed", (await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference)).ProcessingState);
        Assert.Equal(reference, (await context.Set<InvoiceSnapshotRecord>().SingleAsync(item => item.Reference == invoice)).LastEventReference);
    }

    /// <summary>Never transfers a known invoice to a different payer.</summary>
    [Fact]
    public async Task ProcessNext_RejectsConflictingPayerAssociation()
    {
        var clock = new TestClock();
        var firstCustomer = $"cus_{Guid.NewGuid():N}";
        var firstAccount = await CreateCompletedCustomerAsync(firstCustomer, clock);
        var secondCustomer = $"cus_{Guid.NewGuid():N}";
        await CreateCompletedCustomerAsync(secondCustomer, clock);
        var invoice = $"in_{Guid.NewGuid():N}";
        var firstEvent = await AddEventAsync(invoice, "invoice.created", clock.Now, clock.Now);
        var first = new InvoiceEventProcessor(fixture.CreateContextFactory(), new TestSource(invoice, firstCustomer, "open"), clock);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await first.ProcessNextAsync(CancellationToken.None));
        var conflictingEvent = await AddEventAsync(invoice, "invoice.updated", clock.Now, clock.Now);
        var second = new InvoiceEventProcessor(fixture.CreateContextFactory(), new TestSource(invoice, secondCustomer, "paid"), clock);
        Assert.Equal(WebhookEventProcessResult.Failed, await second.ProcessNextAsync(CancellationToken.None));

        await using var context = fixture.CreateContext();
        var snapshot = await context.Set<InvoiceSnapshotRecord>().SingleAsync(item => item.Reference == invoice);
        Assert.Equal(firstAccount, snapshot.BillingAccountId);
        Assert.Equal(firstCustomer, snapshot.CustomerReference);
        Assert.Equal("open", snapshot.Status);
        Assert.Equal(firstEvent, snapshot.LastEventReference);
        var failed = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == conflictingEvent);
        Assert.Equal("failed", failed.ProcessingState);
        Assert.Equal("invalid-data", failed.LastFailureCategory);
    }

    /// <summary>Records a provider subscription reference and rejects later conflicting associations.</summary>
    [Fact]
    public async Task ProcessNext_PreservesSubscriptionAssociation()
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        await CreateCompletedCustomerAsync(customer, clock);
        var invoice = $"in_{Guid.NewGuid():N}";
        var source = new TestSource(invoice, customer, "open");
        var processor = new InvoiceEventProcessor(fixture.CreateContextFactory(), source, clock);
        await AddEventAsync(invoice, "invoice.created", clock.Now, clock.Now);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        source.SubscriptionReference = "sub_test_1";
        var associated = await AddEventAsync(invoice, "invoice.updated", clock.Now, clock.Now);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        source.SubscriptionReference = "sub_other";
        var changed = await AddEventAsync(invoice, "invoice.updated", clock.Now, clock.Now);
        Assert.Equal(WebhookEventProcessResult.Failed, await processor.ProcessNextAsync(CancellationToken.None));
        source.SubscriptionReference = null;
        var missing = await AddEventAsync(invoice, "invoice.updated", clock.Now, clock.Now);
        Assert.Equal(WebhookEventProcessResult.Failed, await processor.ProcessNextAsync(CancellationToken.None));
        await using var verify = fixture.CreateContext();
        var snapshot = await verify.Set<InvoiceSnapshotRecord>().SingleAsync(item => item.Reference == invoice);
        Assert.Equal("sub_test_1", snapshot.SubscriptionReference);
        Assert.Equal(associated, snapshot.LastEventReference);
        var failures = await verify.Set<StripeWebhookRecord>().Where(item => item.Reference == changed || item.Reference == missing).ToArrayAsync();
        Assert.All(failures, item => Assert.Equal("invalid-data", item.LastFailureCategory));
    }

    /// <summary>Retries an invoice event until its customer association is journaled.</summary>
    [Fact]
    public async Task ProcessNext_WaitsForCompletedCustomerAssociation()
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        var accountId = Guid.NewGuid();
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.Add(new BillingAccountRecord { Id = accountId, AuthorityOrganizationId = Guid.NewGuid() });
            await context.SaveChangesAsync();
        }
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), clock);
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, accountId, "customer-v1", CancellationToken.None);
        var invoice = $"in_{Guid.NewGuid():N}";
        var eventReference = await AddEventAsync(invoice, "invoice.paid", clock.Now, clock.Now);
        var processor = new InvoiceEventProcessor(fixture.CreateContextFactory(), new TestSource(invoice, customer, "paid"), clock);

        Assert.Equal(WebhookEventProcessResult.RetryScheduled, await processor.ProcessNextAsync(CancellationToken.None));
        await using (var context = fixture.CreateContext())
        {
            var record = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == eventReference);
            Assert.Equal("customer-not-ready", record.LastFailureCategory);
            Assert.False(await context.Set<InvoiceSnapshotRecord>().AnyAsync(item => item.Reference == invoice));
        }
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, accountId, claim.LeaseId!.Value, customer, null, CancellationToken.None));
        clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        await using var verify = fixture.CreateContext();
        Assert.Equal(accountId, (await verify.Set<InvoiceSnapshotRecord>().SingleAsync(item => item.Reference == invoice)).BillingAccountId);
    }

    /// <summary>Does not process upcoming or deleted invoices, whose current state may not be retrievable.</summary>
    [Theory]
    [InlineData("invoice.upcoming")]
    [InlineData("invoice.deleted")]
    [InlineData("Invoice.paid")]
    public async Task ProcessNext_LeavesUnsupportedInvoiceEventsUntouched(string eventType)
    {
        var clock = new TestClock();
        var invoice = $"in_{Guid.NewGuid():N}";
        var reference = await AddEventAsync(invoice, eventType, clock.Now, clock.Now);
        var source = new TestSource(invoice, $"cus_{Guid.NewGuid():N}", "open");
        var processor = new InvoiceEventProcessor(fixture.CreateContextFactory(), source, clock);
        Assert.Equal(WebhookEventProcessResult.Idle, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(0, source.Calls);
        await using var context = fixture.CreateContext();
        var record = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference);
        Assert.Null(record.ProcessingState);
        Assert.Null(record.ProcessedAt);
        Assert.Equal(0, record.AttemptCount);
    }

    /// <summary>Fails malformed invoice events without calling the provider.</summary>
    [Fact]
    public async Task ProcessNext_QuarantinesMalformedInvoiceEvent()
    {
        var clock = new TestClock();
        var reference = $"evt_{Guid.NewGuid():N}";
        await using (var context = fixture.CreateContext())
        {
            context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
            {
                Reference = reference, EventType = "invoice.paid", OccurredAt = clock.Now, ReceivedAt = clock.Now, Payload = "{}"
            });
            await context.SaveChangesAsync();
        }
        var source = new TestSource($"in_{Guid.NewGuid():N}", $"cus_{Guid.NewGuid():N}", "paid");
        var processor = new InvoiceEventProcessor(fixture.CreateContextFactory(), source, clock);
        Assert.Equal(WebhookEventProcessResult.Failed, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(0, source.Calls);
        await using var verify = fixture.CreateContext();
        var record = await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference);
        Assert.Equal("failed", record.ProcessingState);
        Assert.Equal("invalid-data", record.LastFailureCategory);
        Assert.Null(record.ProcessedAt);
    }

    private async Task<Guid> CreateCompletedCustomerAsync(string customer, TestClock clock)
    {
        var accountId = Guid.NewGuid();
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.Add(new BillingAccountRecord { Id = accountId, AuthorityOrganizationId = Guid.NewGuid() });
            await context.SaveChangesAsync();
        }
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), clock);
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, accountId, "customer-v1", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, accountId, claim.LeaseId!.Value, customer, null, CancellationToken.None));
        return accountId;
    }

    private async Task<string> AddEventAsync(string invoice, string type, DateTimeOffset occurredAt, DateTimeOffset receivedAt)
    {
        var reference = $"evt_{Guid.NewGuid():N}";
        var payload = JsonSerializer.Serialize(new
        {
            id = reference, type, @object = "event", livemode = false,
            data = new { @object = new { id = invoice, @object = "invoice", status = "open" } }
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

    private sealed class TestSource(string invoice, string customer, string status) : IInvoiceStateSource
    {
        public int Calls { get; private set; }
        public string? SubscriptionReference { get; set; }

        public Task<ProviderInvoiceState> GetAsync(string reference, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(invoice, reference);
            return Task.FromResult(new ProviderInvoiceState(customer, new InvoiceView(invoice, null, status, "usd", 1500, 1500,
                DateTimeOffset.FromUnixTimeSeconds(1700000000), null, SubscriptionReference)));
        }
    }
}
