using System.Net;
using System.Text.Json;
using Billing.Application.Payments;
using Billing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Stripe;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises durable, serialized subscription webhook reconciliation.</summary>
[Collection("BillingSql")]
public sealed class SubscriptionEventProcessorTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates processor tests using an isolated migrated database.</summary>
    /// <param name="fixture">The SQL Server fixture.</param>
    public SubscriptionEventProcessorTests(SqlFixture fixture)
    {
        this.fixture = fixture;
    }

    /// <summary>Refreshes current provider state even when event creation times arrive out of order.</summary>
    [Fact]
    public async Task ProcessNext_UsesCurrentStateForOutOfOrderEvents()
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        var accountId = await CreateCompletedCustomerAsync(customer, clock);
        var subscription = $"sub_{Guid.NewGuid():N}";
        var newer = await AddEventAsync(subscription, clock.Now, clock.Now.AddMinutes(-2));
        var older = await AddEventAsync(subscription, clock.Now.AddDays(-1), clock.Now.AddMinutes(-1));
        var source = new TestSource(subscription, customer, "active");
        var processor = new SubscriptionEventProcessor(fixture.CreateContextFactory(), source, clock);

        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(WebhookEventProcessResult.Idle, await processor.ProcessNextAsync(CancellationToken.None));

        await using var context = fixture.CreateContext();
        var snapshot = await context.Set<SubscriptionSnapshotRecord>().SingleAsync(item => item.Reference == subscription);
        Assert.Equal(accountId, snapshot.BillingAccountId);
        Assert.Equal(customer, snapshot.CustomerReference);
        Assert.Equal("active", snapshot.Status);
        Assert.Equal(older, snapshot.LastEventReference);
        Assert.Equal(2, source.Calls);
        var events = await context.Set<StripeWebhookRecord>().Where(item => item.Reference == newer || item.Reference == older).ToArrayAsync();
        Assert.Equal(2, events.Length);
        Assert.All(events, item => { Assert.Equal("processed", item.ProcessingState); Assert.NotNull(item.ProcessedAt); });
        var stored = events.Single(item => item.Reference == older);
        var duplicate = new VerifiedProviderEvent(stored.Reference, stored.EventType, stored.OccurredAt, stored.Payload);
        Assert.Equal(WebhookEnqueueResult.AlreadyRecorded, await new StripeWebhookInbox(fixture.CreateContextFactory()).RecordAsync(duplicate, CancellationToken.None));
        Assert.Equal(WebhookEventProcessResult.Idle, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(2, source.Calls);
    }

    /// <summary>Refreshes pending update state and fails closed on an invalid pending expiration.</summary>
    [Fact]
    public async Task ProcessNext_RecordsPendingUpdateTransitions()
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        var accountId = await CreateCompletedCustomerAsync(customer, clock);
        var subscription = $"sub_{Guid.NewGuid():N}";
        var expiration = clock.Now.AddHours(1);
        var source = new TestSource(subscription, customer, "active") { Pending = true, PendingExpiresAt = expiration };
        var processor = new SubscriptionEventProcessor(fixture.CreateContextFactory(), source, clock);
        await AddEventAsync(subscription, clock.Now, clock.Now);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        await using (var context = fixture.CreateContext())
        {
            var snapshot = await context.Set<SubscriptionSnapshotRecord>().SingleAsync(item => item.Reference == subscription);
            Assert.Equal(accountId, snapshot.BillingAccountId);
            Assert.True(snapshot.HasPendingUpdate);
            Assert.Equal(expiration, snapshot.PendingUpdateExpiresAt);
        }
        source.Pending = false;
        source.PendingExpiresAt = null;
        var applied = await AddEventAsync(subscription, clock.Now, clock.Now, "customer.subscription.pending_update_applied");
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        source.Pending = true;
        var invalid = await AddEventAsync(subscription, clock.Now, clock.Now, "customer.subscription.pending_update_expired");
        Assert.Equal(WebhookEventProcessResult.Failed, await processor.ProcessNextAsync(CancellationToken.None));
        await using var verify = fixture.CreateContext();
        var final = await verify.Set<SubscriptionSnapshotRecord>().SingleAsync(item => item.Reference == subscription);
        Assert.False(final.HasPendingUpdate);
        Assert.Null(final.PendingUpdateExpiresAt);
        Assert.Equal(applied, final.LastEventReference);
        Assert.Equal("invalid-data", (await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == invalid)).LastFailureCategory);
    }

    /// <summary>Enforces consistent pending-update and expiration fields at the database boundary.</summary>
    /// <param name="pending">The pending flag to persist.</param>
    /// <param name="hasExpiration">Whether to persist an expiration.</param>
    [Theory]
    [InlineData(null, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Snapshot_RejectsInconsistentPendingUpdate(bool? pending, bool hasExpiration)
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        await CreateCompletedCustomerAsync(customer, clock);
        var subscription = $"sub_{Guid.NewGuid():N}";
        await AddEventAsync(subscription, clock.Now, clock.Now);
        var processor = new SubscriptionEventProcessor(fixture.CreateContextFactory(), new TestSource(subscription, customer, "active"), clock);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        await using var context = fixture.CreateContext();
        var snapshot = await context.Set<SubscriptionSnapshotRecord>().SingleAsync(item => item.Reference == subscription);
        snapshot.HasPendingUpdate = pending;
        snapshot.PendingUpdateExpiresAt = hasExpiration ? clock.Now.AddHours(1) : null;
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }

    /// <summary>Serializes workers across database connections and prevents duplicate provider refreshes.</summary>
    [Fact]
    public async Task ProcessNext_UsesDatabaseLockAcrossConcurrentWorkers()
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        await CreateCompletedCustomerAsync(customer, clock);
        var subscription = $"sub_{Guid.NewGuid():N}";
        await AddEventAsync(subscription, clock.Now, clock.Now);
        var source = new TestSource(subscription, customer, "active") { Block = true };
        var first = new SubscriptionEventProcessor(fixture.CreateContextFactory(), source, clock);
        var second = new SubscriptionEventProcessor(fixture.CreateContextFactory(), source, clock);
        var running = first.ProcessNextAsync(CancellationToken.None);
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        try
        {
            Assert.Equal(WebhookEventProcessResult.Busy, await second.ProcessNextAsync(CancellationToken.None));
        }
        finally
        {
            source.Release.TrySetResult();
        }
        Assert.Equal(WebhookEventProcessResult.Refreshed, await running);
        Assert.Equal(1, source.Calls);
    }

    /// <summary>Persists retry timing after a provider failure and succeeds after the delay.</summary>
    [Fact]
    public async Task ProcessNext_RetriesTransientProviderFailure()
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        await CreateCompletedCustomerAsync(customer, clock);
        var subscription = $"sub_{Guid.NewGuid():N}";
        var eventReference = await AddEventAsync(subscription, clock.Now, clock.Now);
        var source = new TestSource(subscription, customer, "active") { FailuresRemaining = 1 };
        var processor = new SubscriptionEventProcessor(fixture.CreateContextFactory(), source, clock);

        Assert.Equal(WebhookEventProcessResult.RetryScheduled, await processor.ProcessNextAsync(CancellationToken.None));
        await using (var context = fixture.CreateContext())
        {
            var record = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == eventReference);
            Assert.Null(record.ProcessingState);
            Assert.Equal(1, record.AttemptCount);
            Assert.Equal("provider-unavailable", record.LastFailureCategory);
            Assert.Equal(clock.Now.AddSeconds(30), record.NextAttemptAt);
            Assert.False(await context.Set<SubscriptionSnapshotRecord>().AnyAsync(item => item.Reference == subscription));
        }
        Assert.Equal(WebhookEventProcessResult.Idle, await processor.ProcessNextAsync(CancellationToken.None));
        clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(2, source.Calls);
        await using var verify = fixture.CreateContext();
        var completed = await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == eventReference);
        Assert.Equal("processed", completed.ProcessingState);
        Assert.Equal(1, completed.AttemptCount);
        Assert.Null(completed.LastFailureCategory);
        Assert.Null(completed.NextAttemptAt);
    }

    /// <summary>Classifies provider failures without storing provider error messages.</summary>
    /// <param name="statusCode">The simulated provider response status.</param>
    /// <param name="category">The expected non-sensitive failure category.</param>
    [Theory]
    [InlineData(0, "provider-unavailable")]
    [InlineData(429, "provider-rate-limited")]
    [InlineData(503, "provider-unavailable")]
    [InlineData(403, "provider-rejected")]
    public async Task ProcessNext_ClassifiesStripeFailures(int statusCode, string category)
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        await CreateCompletedCustomerAsync(customer, clock);
        var subscription = $"sub_{Guid.NewGuid():N}";
        var eventReference = await AddEventAsync(subscription, clock.Now, clock.Now);
        var source = new TestSource(subscription, customer, "active") { StripeStatusCode = (HttpStatusCode)statusCode };
        var processor = new SubscriptionEventProcessor(fixture.CreateContextFactory(), source, clock);

        Assert.Equal(WebhookEventProcessResult.RetryScheduled, await processor.ProcessNextAsync(CancellationToken.None));
        await using (var context = fixture.CreateContext())
        {
            var record = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == eventReference);
            Assert.Equal(category, record.LastFailureCategory);
            Assert.Equal(clock.Now.AddSeconds(30), record.NextAttemptAt);
        }
        clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
    }

    /// <summary>Does not project an event until its customer operation is durably associated.</summary>
    [Fact]
    public async Task ProcessNext_WaitsForCompletedCustomerAssociation()
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        var accountId = await CreateAccountAsync();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), clock);
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, accountId, "customer-v1", CancellationToken.None);
        var subscription = $"sub_{Guid.NewGuid():N}";
        await AddEventAsync(subscription, clock.Now, clock.Now);
        var processor = new SubscriptionEventProcessor(fixture.CreateContextFactory(), new TestSource(subscription, customer, "active"), clock);

        Assert.Equal(WebhookEventProcessResult.RetryScheduled, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, accountId, claim.LeaseId!.Value, customer, null, CancellationToken.None));
        clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        await using var context = fixture.CreateContext();
        Assert.Equal(accountId, (await context.Set<SubscriptionSnapshotRecord>().SingleAsync(item => item.Reference == subscription)).BillingAccountId);
    }

    /// <summary>Marks a malformed subscription event failed without contacting the provider.</summary>
    [Fact]
    public async Task ProcessNext_FailsMalformedEventWithoutProviderCall()
    {
        var clock = new TestClock();
        var reference = $"evt_{Guid.NewGuid():N}";
        await using (var context = fixture.CreateContext())
        {
            context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
            {
                Reference = reference, EventType = "customer.subscription.updated", OccurredAt = clock.Now,
                ReceivedAt = clock.Now, Payload = "{}"
            });
            await context.SaveChangesAsync();
        }
        var source = new TestSource($"sub_{Guid.NewGuid():N}", $"cus_{Guid.NewGuid():N}", "active");
        var processor = new SubscriptionEventProcessor(fixture.CreateContextFactory(), source, clock);

        Assert.Equal(WebhookEventProcessResult.Failed, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(0, source.Calls);
        await using var verify = fixture.CreateContext();
        var record = await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference);
        Assert.Equal("failed", record.ProcessingState);
        Assert.Equal("invalid-data", record.LastFailureCategory);
        Assert.Equal(1, record.AttemptCount);
        Assert.Null(record.ProcessedAt);
        Assert.Null(record.NextAttemptAt);
    }

    /// <summary>Stops automatic retries after five failures without blocking later events.</summary>
    [Fact]
    public async Task ProcessNext_QuarantinesRepeatedFailuresAndContinues()
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        await CreateCompletedCustomerAsync(customer, clock);
        var subscription = $"sub_{Guid.NewGuid():N}";
        var failedReference = await AddEventAsync(subscription, clock.Now, clock.Now);
        var source = new TestSource(subscription, customer, "active") { FailuresRemaining = 5 };
        var processor = new SubscriptionEventProcessor(fixture.CreateContextFactory(), source, clock);
        foreach (var delay in new[] { 30, 60, 120, 240 })
        {
            Assert.Equal(WebhookEventProcessResult.RetryScheduled, await processor.ProcessNextAsync(CancellationToken.None));
            clock.Now += TimeSpan.FromSeconds(delay);
        }
        Assert.Equal(WebhookEventProcessResult.Failed, await processor.ProcessNextAsync(CancellationToken.None));
        var nextReference = await AddEventAsync(subscription, clock.Now, clock.Now);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        await using var context = fixture.CreateContext();
        var failed = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == failedReference);
        Assert.Equal("failed", failed.ProcessingState);
        Assert.Equal("provider-unavailable", failed.LastFailureCategory);
        Assert.Equal(5, failed.AttemptCount);
        Assert.Null(failed.NextAttemptAt);
        Assert.Equal(nextReference, (await context.Set<SubscriptionSnapshotRecord>().SingleAsync(item => item.Reference == subscription)).LastEventReference);
    }

    /// <summary>Rolls back processing on shutdown and allows a later worker to retry.</summary>
    [Fact]
    public async Task ProcessNext_CancellationRollsBackAndReleasesLock()
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        await CreateCompletedCustomerAsync(customer, clock);
        var subscription = $"sub_{Guid.NewGuid():N}";
        var reference = await AddEventAsync(subscription, clock.Now, clock.Now);
        var source = new TestSource(subscription, customer, "active") { Block = true };
        var processor = new SubscriptionEventProcessor(fixture.CreateContextFactory(), source, clock);
        using var cancellation = new CancellationTokenSource();
        var running = processor.ProcessNextAsync(cancellation.Token);
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        await using (var context = fixture.CreateContext())
        {
            var record = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference);
            Assert.Null(record.ProcessingState);
            Assert.Equal(0, record.AttemptCount);
            Assert.False(await context.Set<SubscriptionSnapshotRecord>().AnyAsync(item => item.Reference == subscription));
        }
        source.Release.TrySetResult();
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
    }

    /// <summary>Never transfers a known subscription to a different payer during reconciliation.</summary>
    [Fact]
    public async Task ProcessNext_RejectsConflictingPayerAssociation()
    {
        var clock = new TestClock();
        var firstCustomer = $"cus_{Guid.NewGuid():N}";
        var firstAccount = await CreateCompletedCustomerAsync(firstCustomer, clock);
        var otherCustomer = $"cus_{Guid.NewGuid():N}";
        await CreateCompletedCustomerAsync(otherCustomer, clock);
        var subscription = $"sub_{Guid.NewGuid():N}";
        var firstEvent = await AddEventAsync(subscription, clock.Now, clock.Now);
        var first = new SubscriptionEventProcessor(fixture.CreateContextFactory(), new TestSource(subscription, firstCustomer, "active"), clock);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await first.ProcessNextAsync(CancellationToken.None));
        var conflictingEvent = await AddEventAsync(subscription, clock.Now, clock.Now);
        var second = new SubscriptionEventProcessor(fixture.CreateContextFactory(), new TestSource(subscription, otherCustomer, "canceled"), clock);

        Assert.Equal(WebhookEventProcessResult.Failed, await second.ProcessNextAsync(CancellationToken.None));

        await using var context = fixture.CreateContext();
        var snapshot = await context.Set<SubscriptionSnapshotRecord>().SingleAsync(item => item.Reference == subscription);
        Assert.Equal(firstAccount, snapshot.BillingAccountId);
        Assert.Equal(firstCustomer, snapshot.CustomerReference);
        Assert.Equal("active", snapshot.Status);
        Assert.Equal(firstEvent, snapshot.LastEventReference);
        Assert.Equal("failed", (await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == conflictingEvent)).ProcessingState);
    }

    /// <summary>Discards tracked snapshot changes before recording a failed reconciliation.</summary>
    [Fact]
    public async Task ProcessNext_FailureDoesNotCommitPartialSnapshot()
    {
        var clock = new TestClock();
        var customer = $"cus_{Guid.NewGuid():N}";
        await CreateCompletedCustomerAsync(customer, clock);
        var subscription = $"sub_{Guid.NewGuid():N}";
        var firstEvent = await AddEventAsync(subscription, clock.Now, clock.Now);
        var processor = new SubscriptionEventProcessor(fixture.CreateContextFactory(), new TestSource(subscription, customer, "active"), clock);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        var failedEvent = await AddEventAsync(subscription, clock.Now, clock.Now);
        var reconciliation = new WebhookReconciliation(fixture.CreateContextFactory(), clock);

        var result = await reconciliation.ProcessNextAsync("Billing.SubscriptionReconciliation",
            events => events.Where(item => item.Reference == failedEvent),
            async (context, _, cancellationToken) =>
            {
                var snapshot = await context.Set<SubscriptionSnapshotRecord>().SingleAsync(item => item.Reference == subscription, cancellationToken);
                snapshot.Status = "canceled";
                throw new InvalidDataException("Simulated projection failure.");
            }, CancellationToken.None);

        Assert.Equal(WebhookEventProcessResult.Failed, result);
        await using var verify = fixture.CreateContext();
        var stored = await verify.Set<SubscriptionSnapshotRecord>().SingleAsync(item => item.Reference == subscription);
        Assert.Equal("active", stored.Status);
        Assert.Equal(firstEvent, stored.LastEventReference);
        Assert.Equal("failed", (await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == failedEvent)).ProcessingState);
    }

    /// <summary>Leaves invoice events to the separate invoice processor.</summary>
    [Fact]
    public async Task ProcessNext_DoesNotAcknowledgeInvoiceProcessing()
    {
        var clock = new TestClock();
        var reference = $"evt_{Guid.NewGuid():N}";
        await using (var context = fixture.CreateContext())
        {
            context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
            {
                Reference = reference, EventType = "invoice.paid", OccurredAt = clock.Now,
                ReceivedAt = clock.Now, Payload = "{}"
            });
            await context.SaveChangesAsync();
        }
        var source = new TestSource($"sub_{Guid.NewGuid():N}", $"cus_{Guid.NewGuid():N}", "active");
        var processor = new SubscriptionEventProcessor(fixture.CreateContextFactory(), source, clock);
        Assert.Equal(WebhookEventProcessResult.Idle, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(0, source.Calls);
        await using var verify = fixture.CreateContext();
        var record = await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference);
        Assert.Null(record.ProcessingState);
        Assert.Null(record.ProcessedAt);
        Assert.Equal(0, record.AttemptCount);
        verify.Remove(record);
        await verify.SaveChangesAsync();
    }

    private async Task<Guid> CreateCompletedCustomerAsync(string customer, TestClock clock)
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

    private async Task<string> AddEventAsync(string subscription, DateTimeOffset occurredAt, DateTimeOffset receivedAt,
        string type = "customer.subscription.updated")
    {
        var reference = $"evt_{Guid.NewGuid():N}";
        var payload = JsonSerializer.Serialize(new
        {
            id = reference, type, @object = "event", livemode = false,
            data = new { @object = new { id = subscription, @object = "subscription", status = "past_due" } }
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

    private sealed class TestSource(string subscription, string customer, string status) : ISubscriptionStateSource
    {
        public int Calls { get; private set; }
        public int FailuresRemaining { get; set; }
        public HttpStatusCode? StripeStatusCode { get; set; }
        public bool Block { get; init; }
        public bool? Pending { get; set; }
        public DateTimeOffset? PendingExpiresAt { get; set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ProviderSubscriptionState> GetAsync(string reference, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(subscription, reference);
            Started.TrySetResult();
            if (Block)
                await Release.Task.WaitAsync(cancellationToken);
            if (StripeStatusCode is { } statusCode)
            {
                StripeStatusCode = null;
                throw new StripeException(statusCode, null, "Simulated provider failure.");
            }
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                throw new HttpRequestException("Simulated provider failure.");
            }
            return new ProviderSubscriptionState(subscription, customer, status, false, null, null, null, Pending, PendingExpiresAt);
        }
    }
}
