using System.Text.Json;
using Billing.Application.Payments;
using Billing.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises the durable Checkout completion association.</summary>
[Collection("BillingSql")]
public sealed class CheckoutCompletionEventProcessorTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates processor tests using an isolated migrated database.</summary>
    /// <param name="fixture">The SQL Server fixture.</param>
    public CheckoutCompletionEventProcessorTests(SqlFixture fixture) => this.fixture = fixture;

    /// <summary>Retries until session creation is journaled and preserves the original proposal even when payment is pending.</summary>
    [Fact]
    public async Task ProcessNext_WaitsForJournalAndAssociatesCompletedSession()
    {
        var accountId = Guid.NewGuid();
        var organization = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var customer = $"cus_{Guid.NewGuid():N}";
        var session = $"cs_test_Ab{Guid.NewGuid():N}";
        var subscription = $"sub_{Guid.NewGuid():N}";
        var request = JsonSerializer.Serialize(new { version = 2, items = new[]
        {
            new { OrganizationId = organization, ModuleCode = "reports", Seats = 4, PriceReference = "price_reports" }
        } });
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.Add(new BillingAccountRecord { Id = accountId, AuthorityOrganizationId = organization });
            await context.SaveChangesAsync();
        }
        var clock = new TestClock();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), clock);
        var customerClaim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, accountId, "customer-v1", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, accountId, customerClaim.LeaseId!.Value, customer, null, CancellationToken.None));
        var checkoutClaim = await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, operation, request, CancellationToken.None);
        var eventId = await AddEventAsync(session);
        var source = new TestSource(session, customer, subscription);
        var processor = new CheckoutCompletionEventProcessor(fixture.CreateContextFactory(), source, clock);

        Assert.Equal(WebhookEventProcessResult.RetryScheduled, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(0, source.Calls);
        await using (var verify = fixture.CreateContext())
            Assert.Equal("checkout-not-ready", (await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == eventId)).LastFailureCategory);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Checkout, operation, checkoutClaim.LeaseId!.Value,
            session, "https://checkout.stripe.com/c/pay/test", CancellationToken.None));
        clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        await using (var verify = fixture.CreateContext())
        {
            var record = await verify.Set<CheckoutCompletionRecord>().SingleAsync(item => item.SessionReference == session);
            Assert.Equal(accountId, record.BillingAccountId);
            Assert.Equal(customer, record.CustomerReference);
            Assert.Equal(subscription, record.SubscriptionReference);
            Assert.Equal(operation, record.OperationId);
            Assert.Equal(request, record.RequestData);
            Assert.Equal("unpaid", record.PaymentStatus);
            Assert.Equal(eventId, record.LastEventReference);
            Assert.Equal("processed", (await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == eventId)).ProcessingState);
        }
        clock.Now += TimeSpan.FromMinutes(1);
        var failedPayment = await AddEventAsync(session, "checkout.session.async_payment_failed");
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        await using (var verify = fixture.CreateContext())
        {
            var record = await verify.Set<CheckoutCompletionRecord>().SingleAsync(item => item.SessionReference == session);
            Assert.Equal("unpaid", record.PaymentStatus);
            Assert.Equal(failedPayment, record.LastEventReference);
            Assert.Equal(clock.Now, record.RefreshedAt);
        }
        clock.Now += TimeSpan.FromMinutes(1);
        source.PaymentStatus = "paid";
        var succeededPayment = await AddEventAsync(session, "checkout.session.async_payment_succeeded");
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        await using (var verify = fixture.CreateContext())
        {
            var record = await verify.Set<CheckoutCompletionRecord>().SingleAsync(item => item.SessionReference == session);
            Assert.Equal("paid", record.PaymentStatus);
            Assert.Equal(succeededPayment, record.LastEventReference);
        }
        clock.Now += TimeSpan.FromMinutes(1);
        var delayedFailure = await AddEventAsync(session, "checkout.session.async_payment_failed");
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
        await using (var verify = fixture.CreateContext())
        {
            var record = await verify.Set<CheckoutCompletionRecord>().SingleAsync(item => item.SessionReference == session);
            Assert.Equal("paid", record.PaymentStatus);
            Assert.Equal(delayedFailure, record.LastEventReference);
            Assert.Equal(clock.Now, record.RefreshedAt);
        }
        var conflict = await AddEventAsync(session);
        source.Subscription = "sub_other";
        Assert.Equal(WebhookEventProcessResult.Failed, await processor.ProcessNextAsync(CancellationToken.None));
        source.Subscription = subscription;
        source.Status = "open";
        var incomplete = await AddEventAsync(session);
        Assert.Equal(WebhookEventProcessResult.Failed, await processor.ProcessNextAsync(CancellationToken.None));
        source.Status = "complete";
        source.Subscription = null;
        var missingSubscription = await AddEventAsync(session, "checkout.session.async_payment_failed");
        Assert.Equal(WebhookEventProcessResult.Failed, await processor.ProcessNextAsync(CancellationToken.None));
        source.Subscription = subscription;
        source.PaymentStatus = "unknown";
        var invalidPaymentStatus = await AddEventAsync(session, "checkout.session.async_payment_succeeded");
        Assert.Equal(WebhookEventProcessResult.Failed, await processor.ProcessNextAsync(CancellationToken.None));
        await using var final = fixture.CreateContext();
        var finalRecord = await final.Set<CheckoutCompletionRecord>().SingleAsync(item => item.SessionReference == session);
        Assert.Equal(subscription, finalRecord.SubscriptionReference);
        Assert.Equal(delayedFailure, finalRecord.LastEventReference);
        Assert.Equal("paid", finalRecord.PaymentStatus);
        Assert.Equal("invalid-data", (await final.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == conflict)).LastFailureCategory);
        Assert.Equal("invalid-data", (await final.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == incomplete)).LastFailureCategory);
        Assert.Equal("invalid-data", (await final.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == missingSubscription)).LastFailureCategory);
        Assert.Equal("invalid-data", (await final.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == invalidPaymentStatus)).LastFailureCategory);
        var reader = new CheckoutCompletionReader(fixture.CreateContextFactory());
        var completion = await reader.FindAsync(accountId, customer, session, CancellationToken.None);
        Assert.NotNull(completion);
        Assert.Equal(subscription, completion.SubscriptionReference);
        Assert.Equal("paid", completion.PaymentStatus);
        Assert.Equal(4, Assert.Single(completion.Proposal.Items).Seats);
        Assert.Null(await reader.FindAsync(Guid.NewGuid(), customer, session, CancellationToken.None));
        Assert.Null(await reader.FindAsync(accountId, "cus_other", session, CancellationToken.None));
        Assert.Null(await reader.FindAsync(accountId, customer, session.ToUpperInvariant().Replace("CS_TEST_", "cs_test_", StringComparison.Ordinal), CancellationToken.None));
        foreach (var valid in new string?[] { null, "paid", "unpaid", "no_payment_required" })
        {
            await using var context = fixture.CreateContext();
            var record = await context.Set<CheckoutCompletionRecord>().SingleAsync(item => item.SessionReference == session);
            record.PaymentStatus = valid;
            await context.SaveChangesAsync();
            Assert.Equal(valid, (await context.Set<CheckoutCompletionRecord>().AsNoTracking().SingleAsync(item => item.SessionReference == session)).PaymentStatus);
        }
        foreach (var invalid in new[] { "PAID", "paid ", "unknown" })
        {
            await using var context = fixture.CreateContext();
            var record = await context.Set<CheckoutCompletionRecord>().SingleAsync(item => item.SessionReference == session);
            record.PaymentStatus = invalid;
            await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        }
        source.PaymentStatus = "paid";
        source.ThrowUnexpected = true;
        var unexpected = await AddEventAsync(session);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => processor.ProcessNextAsync(CancellationToken.None));
        Assert.DoesNotContain("sensitive-provider-data", failure.ToString(), StringComparison.Ordinal);
        await using (var verify = fixture.CreateContext())
        {
            var pending = await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == unexpected);
            Assert.Null(pending.ProcessingState);
            Assert.Null(pending.LastFailureCategory);
            Assert.Equal(0, pending.AttemptCount);
        }
        source.ThrowUnexpected = false;
        Assert.Equal(WebhookEventProcessResult.Refreshed, await processor.ProcessNextAsync(CancellationToken.None));
    }

    /// <summary>Upgrades an existing completion without inventing a payment status.</summary>
    [Fact]
    public async Task PaymentStatusMigration_PreservesExistingCompletionAsUnknown()
    {
        var connection = new SqlConnectionStringBuilder(fixture.ConnectionString) { InitialCatalog = $"BillingMigration_{Guid.NewGuid():N}" };
        var options = new DbContextOptionsBuilder<BillingDbContext>().UseSqlServer(connection.ConnectionString).Options;
        await using var context = new BillingDbContext(options);
        try
        {
            await context.Database.GetService<IMigrator>().MigrateAsync("20261220231102_AddSubscriptionChangePendingMarker");
            var account = Guid.NewGuid();
            var operation = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            context.BillingAccounts.Add(new BillingAccountRecord { Id = account, AuthorityOrganizationId = Guid.NewGuid() });
            context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
            {
                Reference = "evt_previous", EventType = "checkout.session.completed", OccurredAt = now, ReceivedAt = now, Payload = "{}"
            });
            await context.SaveChangesAsync();
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO [CheckoutCompletions]
                    ([SessionReference], [BillingAccountId], [CustomerReference], [SubscriptionReference], [OperationId], [RequestData], [RefreshedAt], [LastEventReference])
                VALUES ({"cs_test_previous"}, {account}, {"cus_previous"}, {"sub_previous"}, {operation}, {"legacy-request"}, {now}, {"evt_previous"})
                """);
            await context.Database.MigrateAsync();
            var saved = await context.Set<CheckoutCompletionRecord>().AsNoTracking().SingleAsync();
            Assert.Equal(account, saved.BillingAccountId);
            Assert.Equal(operation, saved.OperationId);
            Assert.Equal("legacy-request", saved.RequestData);
            Assert.Null(saved.PaymentStatus);
        }
        finally
        {
            await context.Database.EnsureDeletedAsync();
        }
    }

    /// <summary>Rejects malformed event envelopes without consulting Stripe.</summary>
    [Fact]
    public async Task ProcessNext_RejectsMalformedEvent()
    {
        var id = $"evt_{Guid.NewGuid():N}";
        await using (var context = fixture.CreateContext())
        {
            context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
            {
                Reference = id, EventType = "checkout.session.completed", OccurredAt = DateTimeOffset.UtcNow,
                ReceivedAt = DateTimeOffset.UtcNow, Payload = "{}"
            });
            await context.SaveChangesAsync();
        }
        var source = new TestSource("cs_test_missing", "cus_missing", "sub_missing");
        var processor = new CheckoutCompletionEventProcessor(fixture.CreateContextFactory(), source, TimeProvider.System);
        Assert.Equal(WebhookEventProcessResult.Failed, await processor.ProcessNextAsync(CancellationToken.None));
        Assert.Equal(0, source.Calls);
    }

    private async Task<string> AddEventAsync(string session, string type = "checkout.session.completed")
    {
        var id = $"evt_{Guid.NewGuid():N}";
        var now = DateTimeOffset.UtcNow;
        await using var context = fixture.CreateContext();
        context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
        {
            Reference = id, EventType = type, OccurredAt = now, ReceivedAt = now,
            Payload = JsonSerializer.Serialize(new { id, type, @object = "event", livemode = false,
                data = new { @object = new { id = session, @object = "checkout.session" } } })
        });
        await context.SaveChangesAsync();
        return id;
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestSource(string session, string customer, string subscription) : ICheckoutStatusSource
    {
        public int Calls { get; private set; }
        public string? Subscription { get; set; } = subscription;
        public string Status { get; set; } = "complete";
        public string PaymentStatus { get; set; } = "unpaid";
        public bool ThrowUnexpected { get; set; }
        public Task<CheckoutSessionStatus> GetAsync(string reference, string customerReference, CancellationToken cancellationToken)
        {
            Assert.Equal(session, reference);
            Assert.Equal(customer, customerReference);
            Calls++;
            if (ThrowUnexpected)
                throw new InvalidOperationException("sensitive-provider-data");
            return Task.FromResult(new CheckoutSessionStatus(session, Status, PaymentStatus, Subscription));
        }
    }
}
