using System.Text.Json;
using Billing.Application.Payments;
using Billing.Domain.Subscriptions;
using Billing.Infrastructure.Payments;
using Billing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises durable subscription change submission fencing.</summary>
[Collection("BillingSql")]
public sealed class SubscriptionChangeJournalTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates journal tests using an isolated migrated database.</summary>
    /// <param name="fixture">The SQL Server fixture.</param>
    public SubscriptionChangeJournalTests(SqlFixture fixture) => this.fixture = fixture;

    /// <summary>Fences expired leases and never treats a provider response as a completed change.</summary>
    [Fact]
    public async Task Claim_FencesReclaimsAndKeepsSubmissionUnresolved()
    {
        var clock = new TestClock();
        var (account, subscription) = await SeedAsync(clock);
        var journal = new SubscriptionChangeJournal(fixture.CreateContextFactory(), clock);
        var operation = Guid.NewGuid();
        var first = await journal.ClaimAsync(account, subscription, operation, "canonical-v1", CancellationToken.None);
        Assert.Equal(SubscriptionChangeClaimStatus.Acquired, first.Status);
        Assert.NotNull(first.LeaseId);
        var inFlight = await journal.FindAsync(account, operation, CancellationToken.None);
        Assert.NotNull(inFlight);
        Assert.Equal(account, inFlight.BillingAccountId);
        Assert.Equal(operation, inFlight.OperationId);
        Assert.Equal(subscription, inFlight.SubscriptionReference);
        Assert.Equal("canonical-v1", inFlight.RequestData);
        Assert.Equal(clock.Now, inFlight.CreatedAt);
        Assert.Equal(clock.Now.AddMinutes(5), inFlight.LeaseExpiresAt);
        Assert.Null(inFlight.SubmittedAt);
        Assert.Null(inFlight.Acknowledgement);
        Assert.Null(await journal.FindAsync(Guid.NewGuid(), operation, CancellationToken.None));
        Assert.Null(await journal.FindAsync(account, Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(SubscriptionChangeClaimStatus.Busy, (await journal.ClaimAsync(account, subscription, operation, "canonical-v1", CancellationToken.None)).Status);
        Assert.Equal(SubscriptionChangeClaimStatus.Conflict, (await journal.ClaimAsync(account, subscription, operation, "CANONICAL-v1", CancellationToken.None)).Status);
        Assert.Equal(SubscriptionChangeClaimStatus.Conflict, (await journal.ClaimAsync(account, subscription, Guid.NewGuid(), "other", CancellationToken.None)).Status);
        clock.Now += TimeSpan.FromMinutes(5);
        var reclaimed = await journal.ClaimAsync(account, subscription, operation, "canonical-v1", CancellationToken.None);
        Assert.Equal(SubscriptionChangeClaimStatus.Acquired, reclaimed.Status);
        Assert.NotEqual(first.LeaseId, reclaimed.LeaseId);
        var expiresAt = clock.Now.AddHours(1);
        var observation = new SubscriptionChangeAcknowledgement(true, expiresAt, true, "in_test", true);
        Assert.False(await journal.MarkSubmittedAsync(account, operation, first.LeaseId!.Value, observation, CancellationToken.None));
        Assert.True(await journal.MarkSubmittedAsync(account, operation, reclaimed.LeaseId!.Value, observation, CancellationToken.None));
        Assert.False(await journal.MarkSubmittedAsync(account, operation, reclaimed.LeaseId.Value,
            new SubscriptionChangeAcknowledgement(false, null, false, null), CancellationToken.None));
        Assert.Equal(SubscriptionChangeClaimStatus.Submitted, (await journal.ClaimAsync(account, subscription, operation, "canonical-v1", CancellationToken.None)).Status);
        Assert.Equal(SubscriptionChangeClaimStatus.Conflict, (await journal.ClaimAsync(account, subscription, Guid.NewGuid(), "other", CancellationToken.None)).Status);
        var submitted = await journal.FindAsync(account, operation, CancellationToken.None);
        Assert.NotNull(submitted);
        Assert.Equal(observation, submitted.Acknowledgement);
        Assert.Equal(clock.Now, submitted.SubmittedAt);
        Assert.Null(submitted.LeaseExpiresAt);
        await using var verify = fixture.CreateContext();
        var record = await verify.Set<SubscriptionChangeOperationRecord>().SingleAsync(item => item.BillingAccountId == account);
        Assert.Equal(clock.Now, record.SubmittedAt);
        Assert.Null(record.LeaseId);
        Assert.Null(record.LeaseExpiresAt);
        Assert.True(record.ObservedHasPendingUpdate);
        Assert.Equal(expiresAt, record.ObservedPendingUpdateExpiresAt);
        Assert.True(record.ObservedPendingMarkerMatches);
        Assert.True(record.ObservedLatestInvoiceReported);
        Assert.Equal("in_test", record.ObservedLatestInvoiceReference);
    }

    /// <summary>Rejects inconsistent observations without recording a provider response.</summary>
    [Fact]
    public async Task MarkSubmitted_RejectsInconsistentObservations()
    {
        var clock = new TestClock();
        var (account, subscription) = await SeedAsync(clock);
        var journal = new SubscriptionChangeJournal(fixture.CreateContextFactory(), clock);
        var operation = Guid.NewGuid();
        var claim = await journal.ClaimAsync(account, subscription, operation, "request", CancellationToken.None);
        var invalid = new[]
        {
            new SubscriptionChangeAcknowledgement(true, null, false, null),
            new SubscriptionChangeAcknowledgement(false, clock.Now, false, null),
            new SubscriptionChangeAcknowledgement(null, clock.Now, false, null),
            new SubscriptionChangeAcknowledgement(null, null, false, "in_test"),
            new SubscriptionChangeAcknowledgement(null, null, true, "invalid"),
            new SubscriptionChangeAcknowledgement(null, null, false, null, true),
            new SubscriptionChangeAcknowledgement(false, null, false, null, false)
        };
        foreach (var observation in invalid)
            await Assert.ThrowsAsync<ArgumentException>(() => journal.MarkSubmittedAsync(account, operation, claim.LeaseId!.Value,
                observation, CancellationToken.None));
        await using var verify = fixture.CreateContext();
        var record = await verify.Set<SubscriptionChangeOperationRecord>().SingleAsync(item => item.BillingAccountId == account);
        Assert.Null(record.SubmittedAt);
        Assert.Equal(claim.LeaseId, record.LeaseId);
        Assert.False(record.ObservedLatestInvoiceReported);
    }

    /// <summary>Enforces marker consistency even when the journal API is bypassed.</summary>
    /// <param name="submitted">Whether a response was recorded.</param>
    /// <param name="pending">The pending-update flag.</param>
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, false)]
    public async Task PendingMarkerConstraint_RejectsUnsubmittedOrNonPendingObservations(bool submitted, bool? pending)
    {
        var clock = new TestClock();
        var (account, subscription) = await SeedAsync(clock);
        var journal = new SubscriptionChangeJournal(fixture.CreateContextFactory(), clock);
        await journal.ClaimAsync(account, subscription, Guid.NewGuid(), "request", CancellationToken.None);
        await using var context = fixture.CreateContext();
        var record = await context.Set<SubscriptionChangeOperationRecord>().SingleAsync(item => item.BillingAccountId == account);
        if (submitted)
        {
            record.SubmittedAt = clock.Now;
            record.LeaseId = null;
            record.LeaseExpiresAt = null;
        }
        record.ObservedHasPendingUpdate = pending;
        record.ObservedPendingMarkerMatches = false;
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }

    /// <summary>Rejects inconsistent observations even when the journal API is bypassed.</summary>
    /// <param name="pending">The pending-update flag.</param>
    /// <param name="expires">Whether an expiration is present.</param>
    /// <param name="submitted">Whether a response was recorded.</param>
    /// <param name="invoiceReported">Whether the latest invoice was reported.</param>
    /// <param name="invoicePresent">Whether an invoice identifier is present.</param>
    [Theory]
    [InlineData(true, false, true, false, false)]
    [InlineData(false, true, true, false, false)]
    [InlineData(null, true, true, false, false)]
    [InlineData(false, false, false, false, false)]
    [InlineData(null, false, false, true, false)]
    [InlineData(null, false, true, false, true)]
    public async Task ObservationConstraint_RejectsInconsistentFields(bool? pending, bool expires, bool submitted, bool invoiceReported, bool invoicePresent)
    {
        var clock = new TestClock();
        var (account, subscription) = await SeedAsync(clock);
        var journal = new SubscriptionChangeJournal(fixture.CreateContextFactory(), clock);
        var operation = Guid.NewGuid();
        await journal.ClaimAsync(account, subscription, operation, "request", CancellationToken.None);
        await using var context = fixture.CreateContext();
        var record = await context.Set<SubscriptionChangeOperationRecord>().SingleAsync(item => item.BillingAccountId == account);
        if (submitted)
        {
            record.SubmittedAt = clock.Now;
            record.LeaseId = null;
            record.LeaseExpiresAt = null;
        }
        record.ObservedHasPendingUpdate = pending;
        record.ObservedPendingUpdateExpiresAt = expires ? clock.Now.AddHours(1) : null;
        record.ObservedLatestInvoiceReported = invoiceReported;
        record.ObservedLatestInvoiceReference = invoicePresent ? "in_test" : null;
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }

    /// <summary>Stops automatic retries at the conservative provider idempotency boundary.</summary>
    [Fact]
    public async Task Claim_RequiresReconciliationAfterRetryWindow()
    {
        var clock = new TestClock();
        var (account, subscription) = await SeedAsync(clock);
        var journal = new SubscriptionChangeJournal(fixture.CreateContextFactory(), clock);
        var operation = Guid.NewGuid();
        Assert.Equal(SubscriptionChangeClaimStatus.Acquired, (await journal.ClaimAsync(account, subscription, operation, "request", CancellationToken.None)).Status);
        clock.Now += TimeSpan.FromHours(23);
        Assert.Equal(SubscriptionChangeClaimStatus.NeedsReconciliation, (await journal.ClaimAsync(account, subscription, operation, "request", CancellationToken.None)).Status);
        Assert.Equal(SubscriptionChangeClaimStatus.Conflict, (await journal.ClaimAsync(account, subscription, Guid.NewGuid(), "different", CancellationToken.None)).Status);
    }

    /// <summary>Serializes concurrent attempts using the subscription uniqueness constraint.</summary>
    [Fact]
    public async Task Claim_OnlyOneConcurrentOperationWins()
    {
        var clock = new TestClock();
        var (account, subscription) = await SeedAsync(clock);
        var journal = new SubscriptionChangeJournal(fixture.CreateContextFactory(), clock);
        var claims = await Task.WhenAll(
            journal.ClaimAsync(account, subscription, Guid.NewGuid(), "first", CancellationToken.None),
            journal.ClaimAsync(account, subscription, Guid.NewGuid(), "second", CancellationToken.None));
        Assert.Single(claims, item => item.Status == SubscriptionChangeClaimStatus.Acquired);
        Assert.Single(claims, item => item.Status == SubscriptionChangeClaimStatus.Conflict);
        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.Set<SubscriptionChangeOperationRecord>().CountAsync(item => item.SubscriptionReference == subscription));
    }

    /// <summary>Returns a single lease when the same operation is claimed concurrently.</summary>
    [Fact]
    public async Task Claim_ConcurrentRetriesShareOneOperation()
    {
        var clock = new TestClock();
        var (account, subscription) = await SeedAsync(clock);
        var journal = new SubscriptionChangeJournal(fixture.CreateContextFactory(), clock);
        var operation = Guid.NewGuid();
        var claims = await Task.WhenAll(
            journal.ClaimAsync(account, subscription, operation, "request", CancellationToken.None),
            journal.ClaimAsync(account, subscription, operation, "request", CancellationToken.None));
        Assert.Single(claims, item => item.Status == SubscriptionChangeClaimStatus.Acquired);
        Assert.Single(claims, item => item.Status == SubscriptionChangeClaimStatus.Busy);
    }

    /// <summary>Preserves the complete canonical request and allocation when read back from SQL.</summary>
    [Fact]
    public async Task Journal_PersistsAndRestoresCompleteChangeRequest()
    {
        var clock = new TestClock();
        var (accountId, subscription) = await SeedAsync(clock);
        string customer;
        string session;
        Guid organization;
        await using (var context = fixture.CreateContext())
        {
            var account = await context.BillingAccounts.SingleAsync(item => item.Id == accountId);
            customer = account.CustomerReference!;
            organization = account.AuthorityOrganizationId;
            session = (await context.Set<CheckoutCompletionRecord>().SingleAsync(item => item.BillingAccountId == accountId)).SessionReference;
        }
        var operation = Guid.NewGuid();
        var provider = new StripeSubscriptionChangeSubmission(accountId, operation, customer, subscription,
            [new("si_reports", null, 3, false)]);
        var page = new SubscriptionItemPage([new("si_reports", "price_reports", 2, null, null)], null, false);
        var catalog = new CheckoutCatalog([new("reports", "price_reports")],
            new Uri("https://example.test/success"), new Uri("https://example.test/cancel"));
        var request = SubscriptionChangeJournalRequest.Create(session, provider, page, [new ModulePurchase(organization, "reports", 3)], catalog);
        var journal = new SubscriptionChangeJournal(fixture.CreateContextFactory(), clock);
        var claim = await journal.ClaimAsync(accountId, subscription, operation, request.CanonicalData, CancellationToken.None);
        Assert.Equal(SubscriptionChangeClaimStatus.Acquired, claim.Status);
        var persisted = await journal.FindAsync(accountId, operation, CancellationToken.None);
        Assert.NotNull(persisted);
        var restored = SubscriptionChangeJournalRequest.Restore(persisted);
        Assert.Equal(request.CanonicalData, restored.CanonicalData);
        Assert.Equal(provider.CanonicalData, restored.Provider.CanonicalData);
        Assert.Equal(session, restored.SessionReference);
        Assert.Equal(organization, Assert.Single(restored.Purchases).OrganizationId);
    }

    /// <summary>Binds the preflight's exact resolved allocation and provider items to the canonical request.</summary>
    [Fact]
    public void PreparedPlan_BindsResolvedPricesAndProviderChanges()
    {
        var account = Guid.NewGuid();
        var organization = Guid.NewGuid();
        var purchase = new ModulePurchase(organization, "reports", 3);
        var completion = new CheckoutCompletion("cs_test_1", "sub_test", new CheckoutProposal(Guid.NewGuid(), true, [purchase]),
            DateTimeOffset.UtcNow, "unpaid");
        var basis = new CheckoutComparisonBasis(completion, [new CheckoutLine("price_reports", 2)]);
        var authorized = new AuthorizedSubscriptionChange(account, "cs_test_1", "cus_test", basis,
            [new ResolvedSubscriptionChangeAllocation(purchase, "price_reports")], new Dictionary<string, long> { ["price_reports"] = 3 });
        var page = new SubscriptionItemPage([new("si_reports", "price_reports", 2, null, null)], null, false);
        var plan = new PreparedSubscriptionChange(authorized, page, [new("si_reports", null, 3, false)]);
        var operation = Guid.NewGuid();

        var request = SubscriptionChangeJournalRequest.Create(plan, operation);
        Assert.Equal(account, request.Provider.AccountId);
        Assert.Equal(operation, request.Provider.OperationId);
        Assert.Equal("cus_test", request.Provider.CustomerReference);
        Assert.Equal("sub_test", request.Provider.SubscriptionReference);
        var savedPurchase = Assert.Single(request.Purchases);
        Assert.Equal(purchase.OrganizationId, savedPurchase.OrganizationId);
        Assert.Equal(purchase.ModuleCode, savedPurchase.ModuleCode);
        Assert.Equal(purchase.Seats, savedPurchase.Seats);
        Assert.Equal(new CheckoutLine("price_reports", 2), Assert.Single(request.BaselineLines));
        Assert.Equal(new CheckoutLine("price_reports", 3), Assert.Single(request.DesiredLines));
        Assert.Equal(plan.Changes, request.Provider.Items);
        Assert.Throws<ArgumentException>(() => SubscriptionChangeJournalRequest.Create(plan with
        {
            Changes = [new SubscriptionChangeItem("si_reports", null, 4, false)]
        }, operation));
        Assert.Throws<ArgumentException>(() => SubscriptionChangeJournalRequest.Create(plan with
        {
            Page = page with { NextCursor = "si_more" }
        }, operation));
    }

    /// <summary>Retries an uncertain submission from its persisted request without releasing the subscription fence.</summary>
    [Fact]
    public async Task Coordinator_RetriesExactJournaledRequestAndRetainsFence()
    {
        var clock = new TestClock();
        var (accountId, subscription) = await SeedAsync(clock);
        string customer;
        string session;
        Guid organization;
        await using (var context = fixture.CreateContext())
        {
            var account = await context.BillingAccounts.SingleAsync(item => item.Id == accountId);
            customer = account.CustomerReference!;
            organization = account.AuthorityOrganizationId;
            var completion = await context.Set<CheckoutCompletionRecord>().SingleAsync(item => item.BillingAccountId == accountId);
            session = completion.SessionReference;
            completion.RequestData = JsonSerializer.Serialize(new { version = 2, items = new[]
            {
                new { OrganizationId = organization, ModuleCode = "reports", Seats = 2, PriceReference = "price_reports" }
            } });
            await context.SaveChangesAsync();
        }
        var operation = Guid.NewGuid();
        var provider = new StripeSubscriptionChangeSubmission(accountId, operation, customer, subscription, [new("si_reports", null, 3, false)]);
        var page = new SubscriptionItemPage([new("si_reports", "price_reports", 2, null, null)], null, false);
        var catalog = new CheckoutCatalog([new("reports", "price_reports")],
            new Uri("https://example.test/success"), new Uri("https://example.test/cancel"));
        var request = SubscriptionChangeJournalRequest.Create(session, provider, page, [new ModulePurchase(organization, "reports", 3)], catalog);
        var journal = new SubscriptionChangeJournal(fixture.CreateContextFactory(), clock);
        var submitter = new CoordinatorSubmitter { Fail = true };
        var coordinator = new SubscriptionChangeSubmissionCoordinator(new CheckoutCompletionReader(fixture.CreateContextFactory()), journal, submitter);

        await Assert.ThrowsAsync<HttpRequestException>(() => coordinator.SubmitAsync(request, CancellationToken.None));
        var saved = await journal.FindAsync(accountId, operation, CancellationToken.None);
        Assert.NotNull(saved);
        Assert.Null(saved.SubmittedAt);
        Assert.Equal(SubscriptionChangeClaimStatus.Busy, await coordinator.SubmitAsync(request, CancellationToken.None));
        Assert.Equal(1, submitter.Calls);
        clock.Now += TimeSpan.FromMinutes(5);
        submitter.Fail = false;
        var restored = SubscriptionChangeJournalRequest.Restore(saved);
        Assert.Equal(SubscriptionChangeClaimStatus.Submitted, await coordinator.SubmitAsync(restored, CancellationToken.None));
        Assert.Equal(2, submitter.Calls);
        Assert.Equal(provider.CanonicalData, submitter.LastRequest);
        var recorded = await journal.FindAsync(accountId, operation, CancellationToken.None);
        Assert.NotNull(recorded);
        Assert.Equal(clock.Now, recorded.SubmittedAt);
        Assert.Equal(submitter.Observation, recorded.Acknowledgement);
        Assert.Equal(SubscriptionChangeClaimStatus.Submitted, await coordinator.SubmitAsync(restored, CancellationToken.None));
        Assert.Equal(2, submitter.Calls);
        Assert.Equal(SubscriptionChangeClaimStatus.Conflict,
            (await journal.ClaimAsync(accountId, subscription, Guid.NewGuid(), "different", CancellationToken.None)).Status);
    }

    /// <summary>Rejects missing payer associations and fails on inconsistent customer records.</summary>
    [Fact]
    public async Task Claim_RequiresRecordedMatchingCustomerAssociation()
    {
        var clock = new TestClock();
        var (account, subscription) = await SeedAsync(clock);
        var journal = new SubscriptionChangeJournal(fixture.CreateContextFactory(), clock);
        Assert.Equal(SubscriptionChangeClaimStatus.Conflict,
            (await journal.ClaimAsync(Guid.NewGuid(), subscription, Guid.NewGuid(), "request", CancellationToken.None)).Status);
        Assert.Equal(SubscriptionChangeClaimStatus.Conflict,
            (await journal.ClaimAsync(account, "sub_other", Guid.NewGuid(), "request", CancellationToken.None)).Status);
        await using (var context = fixture.CreateContext())
        {
            var record = await context.BillingAccounts.SingleAsync(item => item.Id == account);
            record.CustomerReference = $"cus_{Guid.NewGuid():N}";
            await context.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => journal.ClaimAsync(account, subscription, Guid.NewGuid(), "request", CancellationToken.None));
    }

    private async Task<(Guid Account, string Subscription)> SeedAsync(TestClock clock)
    {
        var account = Guid.NewGuid();
        var customer = $"cus_{Guid.NewGuid():N}";
        var subscription = $"sub_{Guid.NewGuid():N}";
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.Add(new BillingAccountRecord { Id = account, AuthorityOrganizationId = Guid.NewGuid() });
            await context.SaveChangesAsync();
        }
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), clock);
        var claim = await journal.ClaimAsync(account, ExternalOperationKind.Customer, account, "customer-v1", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(account, ExternalOperationKind.Customer, account, claim.LeaseId!.Value, customer, null, CancellationToken.None));
        await using (var context = fixture.CreateContext())
        {
            var eventId = $"evt_{Guid.NewGuid():N}";
            context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
            {
                Reference = eventId, EventType = "checkout.session.completed", OccurredAt = clock.Now, ReceivedAt = clock.Now,
                Payload = "{}", ProcessingState = "processed", ProcessedAt = clock.Now
            });
            context.Set<CheckoutCompletionRecord>().Add(new CheckoutCompletionRecord
            {
                SessionReference = $"cs_test_{Guid.NewGuid():N}", BillingAccountId = account, CustomerReference = customer,
                 SubscriptionReference = subscription, OperationId = Guid.NewGuid(), RequestData = "{}", RefreshedAt = clock.Now, LastEventReference = eventId,
                 PaymentStatus = "unpaid"
            });
            await context.SaveChangesAsync();
        }
        return (account, subscription);
    }

    private sealed class CoordinatorSubmitter : ISubscriptionChangeSubmitter
    {
        public bool Fail { get; set; }
        public int Calls { get; private set; }
        public string? LastRequest { get; private set; }
        public SubscriptionChangeAcknowledgement Observation { get; } = new(false, null, true, "in_test");

        public Task<SubscriptionChangeAcknowledgement> SubmitAsync(StripeSubscriptionChangeSubmission request, CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request.CanonicalData;
            if (Fail)
                throw new HttpRequestException("Simulated uncertain provider outcome.");
            return Task.FromResult(Observation);
        }
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
