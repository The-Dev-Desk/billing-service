using Billing.Application.Payments;
using Billing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Tests SQL-backed provider-operation leasing and reconciliation boundaries.</summary>
[Collection("BillingSql")]
public sealed class ExternalOperationJournalTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates journal tests using an isolated SQL Server.</summary>
    /// <param name="fixture">The migrated SQL fixture.</param>
    public ExternalOperationJournalTests(SqlFixture fixture)
    {
        this.fixture = fixture;
    }

    /// <summary>Allows only one concurrent caller to acquire an operation.</summary>
    [Fact]
    public async Task Claim_ConcurrentRequestsHaveOneLeaseOwner()
    {
        var accountId = await CreateAccountAsync();
        var operationId = Guid.NewGuid();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), new TestClock());

        var claims = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => journal.ClaimAsync(accountId,
            ExternalOperationKind.Checkout, operationId, "canonical-request", CancellationToken.None)));

        Assert.Equal(1, claims.Count(claim => claim.Status == ExternalOperationClaimStatus.Acquired));
        Assert.Equal(7, claims.Count(claim => claim.Status == ExternalOperationClaimStatus.Busy));
    }

    /// <summary>Recovery only claims the existing operation and never inserts or replaces one.</summary>
    [Fact]
    public async Task ClaimExistingCheckout_RejectsMissingAndStaleOperations()
    {
        var accountId = await CreateAccountAsync();
        var operationId = Guid.NewGuid();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), new TestClock());

        Assert.Equal(ExternalOperationClaimStatus.Conflict,
            (await journal.ClaimExistingCheckoutAsync(accountId, operationId, "request", CancellationToken.None)).Status);
        await using (var context = fixture.CreateContext())
            Assert.False(await context.Set<ExternalOperationRecord>().AnyAsync(item => item.BillingAccountId == accountId));

        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, operationId, "request", CancellationToken.None);
        Assert.Equal(ExternalOperationClaimStatus.Conflict,
            (await journal.ClaimExistingCheckoutAsync(accountId, Guid.NewGuid(), "request", CancellationToken.None)).Status);
        Assert.Equal(ExternalOperationClaimStatus.Conflict,
            (await journal.ClaimExistingCheckoutAsync(accountId, operationId, "changed", CancellationToken.None)).Status);
        Assert.Equal(ExternalOperationClaimStatus.Busy,
            (await journal.ClaimExistingCheckoutAsync(accountId, operationId, "request", CancellationToken.None)).Status);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Checkout, operationId, claim.LeaseId!.Value,
            "cs_test_1", "https://checkout.stripe.com/c/pay/test", CancellationToken.None));
        Assert.Equal(ExternalOperationClaimStatus.Completed,
            (await journal.ClaimExistingCheckoutAsync(accountId, operationId, "request", CancellationToken.None)).Status);
    }

    /// <summary>Allows a single replacement claimant and preserves the retired attempt.</summary>
    [Fact]
    public async Task ClaimReplacement_ConcurrentAttemptsKeepOneLeaseAndRetainHistory()
    {
        var accountId = await CreateAccountAsync();
        var initialId = Guid.NewGuid();
        var clock = new TestClock();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), clock);
        var initial = await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, initialId, "initial", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Checkout, initialId, initial.LeaseId!.Value,
            "cs_test_old", "https://checkout.stripe.com/c/pay/old", CancellationToken.None));
        var attempts = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();
        var claims = await Task.WhenAll(attempts.Select(id => journal.ClaimReplacementAsync(accountId, "cs_test_old", id, "replacement", CancellationToken.None)));
        Assert.Single(claims, claim => claim.Status == ExternalOperationClaimStatus.Acquired);
        Assert.Equal(7, claims.Count(claim => claim.Status == ExternalOperationClaimStatus.Conflict));
        var winnerIndex = Array.FindIndex(claims, claim => claim.Status == ExternalOperationClaimStatus.Acquired);
        var winner = attempts[winnerIndex];
        var lease = claims[winnerIndex].LeaseId!.Value;
        Assert.Equal(ExternalOperationClaimStatus.Busy, (await journal.ClaimReplacementAsync(accountId, "cs_test_old", winner, "replacement", CancellationToken.None)).Status);
        Assert.Equal(ExternalOperationClaimStatus.Conflict, (await journal.ClaimReplacementAsync(accountId, "cs_test_old", winner, "changed", CancellationToken.None)).Status);
        Assert.False(await journal.CompleteAsync(accountId, ExternalOperationKind.Checkout, initialId, initial.LeaseId.Value,
            "cs_test_old", "https://checkout.stripe.com/c/pay/old", CancellationToken.None));
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Checkout, winner, lease,
            "cs_test_new", "https://checkout.stripe.com/c/pay/new", CancellationToken.None));
        Assert.Equal(ExternalOperationClaimStatus.Completed, (await journal.ClaimReplacementAsync(accountId, "cs_test_old", winner, "replacement", CancellationToken.None)).Status);
        Assert.Equal(ExternalOperationClaimStatus.Conflict, (await journal.ClaimReplacementAsync(accountId, "cs_test_new", initialId, "another", CancellationToken.None)).Status);
        await using var verify = fixture.CreateContext();
        var retired = await verify.Set<RetiredCheckoutRecord>().SingleAsync(item => item.BillingAccountId == accountId);
        Assert.Equal(initialId, retired.OperationId);
        Assert.Equal("initial", retired.RequestData);
        Assert.Equal("cs_test_old", retired.SessionReference);
    }

    /// <summary>Fences concurrent retries and stops automatic replacement retries after the safe window.</summary>
    [Fact]
    public async Task ClaimReplacement_IdenticalRetriesShareLeaseAndExpireSafely()
    {
        var accountId = await CreateAccountAsync();
        var initialId = Guid.NewGuid();
        var replacementId = Guid.NewGuid();
        var clock = new TestClock();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), clock);
        var initial = await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, initialId, "initial", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Checkout, initialId, initial.LeaseId!.Value,
            "cs_test_old", "https://checkout.stripe.com/c/pay/old", CancellationToken.None));
        var claims = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => journal.ClaimReplacementAsync(accountId,
            "cs_test_old", replacementId, "replacement", CancellationToken.None)));
        Assert.Single(claims, claim => claim.Status == ExternalOperationClaimStatus.Acquired);
        Assert.Equal(7, claims.Count(claim => claim.Status == ExternalOperationClaimStatus.Busy));
        var firstLease = claims.Single(claim => claim.Status == ExternalOperationClaimStatus.Acquired).LeaseId!.Value;
        clock.Now += TimeSpan.FromMinutes(6);
        var renewed = await journal.ClaimReplacementAsync(accountId, "cs_test_old", replacementId, "replacement", CancellationToken.None);
        Assert.Equal(ExternalOperationClaimStatus.Acquired, renewed.Status);
        Assert.False(await journal.CompleteAsync(accountId, ExternalOperationKind.Checkout, replacementId, firstLease,
            "cs_test_new", "https://checkout.stripe.com/c/pay/new", CancellationToken.None));
        clock.Now += TimeSpan.FromHours(23);
        Assert.Equal(ExternalOperationClaimStatus.NeedsReconciliation,
            (await journal.ClaimReplacementAsync(accountId, "cs_test_old", replacementId, "replacement", CancellationToken.None)).Status);
    }

    /// <summary>Releases only the matching incomplete Checkout lease and preserves the operation parameters.</summary>
    [Fact]
    public async Task ReleaseCheckout_FencesStaleOwnersAndPreservesCompletedResults()
    {
        var accountId = await CreateAccountAsync();
        var operationId = Guid.NewGuid();
        var clock = new TestClock();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), clock);
        var first = await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, operationId, "request", CancellationToken.None);
        clock.Now += TimeSpan.FromMinutes(6);
        var second = await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, operationId, "request", CancellationToken.None);

        Assert.False(await journal.ReleaseCheckoutBeforeProviderCallAsync(accountId, Guid.NewGuid(), second.LeaseId!.Value, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => journal.ReleaseCheckoutBeforeProviderCallAsync(accountId, operationId, Guid.Empty, CancellationToken.None));
        Assert.False(await journal.ReleaseCheckoutBeforeProviderCallAsync(accountId, operationId, first.LeaseId!.Value, CancellationToken.None));
        Assert.Equal(ExternalOperationClaimStatus.Busy, (await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, operationId, "request", CancellationToken.None)).Status);
        Assert.True(await journal.ReleaseCheckoutBeforeProviderCallAsync(accountId, operationId, second.LeaseId!.Value, CancellationToken.None));
        Assert.False(await journal.ReleaseCheckoutBeforeProviderCallAsync(accountId, operationId, second.LeaseId!.Value, CancellationToken.None));
        Assert.Equal(ExternalOperationClaimStatus.Conflict, (await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, operationId, "changed", CancellationToken.None)).Status);
        Assert.Equal(ExternalOperationClaimStatus.Conflict, (await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, Guid.NewGuid(), "request", CancellationToken.None)).Status);

        var third = await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, operationId, "request", CancellationToken.None);
        Assert.Equal(ExternalOperationClaimStatus.Acquired, third.Status);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Checkout, operationId, third.LeaseId!.Value,
            "cs_test_1", "https://checkout.stripe.com/c/pay/test", CancellationToken.None));
        Assert.False(await journal.ReleaseCheckoutBeforeProviderCallAsync(accountId, operationId, third.LeaseId.Value, CancellationToken.None));
        Assert.Equal(ExternalOperationClaimStatus.Completed, (await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, operationId, "request", CancellationToken.None)).Status);

        var customer = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, operationId, "customer", CancellationToken.None);
        Assert.False(await journal.ReleaseCheckoutBeforeProviderCallAsync(accountId, operationId, customer.LeaseId!.Value, CancellationToken.None));
        Assert.Equal(ExternalOperationClaimStatus.Busy, (await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, operationId, "customer", CancellationToken.None)).Status);
    }

    /// <summary>Fences expired lease holders and atomically records the customer association.</summary>
    [Fact]
    public async Task Complete_RejectsStaleLeaseAndRecordsCustomer()
    {
        var accountId = await CreateAccountAsync();
        var operationId = Guid.NewGuid();
        var clock = new TestClock();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), clock);
        var first = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, operationId, "customer", CancellationToken.None);
        clock.Now += TimeSpan.FromMinutes(6);
        var second = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, operationId, "customer", CancellationToken.None);
        var customer = $"cus_{Guid.NewGuid():N}";

        Assert.Equal(ExternalOperationClaimStatus.Acquired, first.Status);
        Assert.Equal(ExternalOperationClaimStatus.Acquired, second.Status);
        Assert.False(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, operationId, first.LeaseId!.Value, customer, null, CancellationToken.None));
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, operationId, second.LeaseId!.Value, customer, null, CancellationToken.None));
        var completed = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, operationId, "customer", CancellationToken.None);
        Assert.Equal(ExternalOperationClaimStatus.Completed, completed.Status);
        Assert.Equal(customer, completed.ResultReference);
        await using var context = fixture.CreateContext();
        Assert.Equal(customer, (await context.BillingAccounts.SingleAsync(account => account.Id == accountId)).CustomerReference);
    }

    /// <summary>Rejects changed operation keys or parameters and returns a recorded checkout result.</summary>
    [Fact]
    public async Task Claim_EnforcesStableParametersAndReplaysResult()
    {
        var accountId = await CreateAccountAsync();
        var operationId = Guid.NewGuid();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), new TestClock());
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, operationId, "request-a", CancellationToken.None);

        Assert.Equal(ExternalOperationClaimStatus.Conflict, (await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, operationId, "request-b", CancellationToken.None)).Status);
        Assert.Equal(ExternalOperationClaimStatus.Conflict, (await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, Guid.NewGuid(), "request-a", CancellationToken.None)).Status);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Checkout, operationId, claim.LeaseId!.Value,
            "cs_test_1", "https://checkout.stripe.com/c/pay/test", CancellationToken.None));
        var replay = await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, operationId, "request-a", CancellationToken.None);
        Assert.Equal(ExternalOperationClaimStatus.Completed, replay.Status);
        Assert.Equal("cs_test_1", replay.ResultReference);
        Assert.Equal("https://checkout.stripe.com/c/pay/test", replay.ResultUrl);
    }

    /// <summary>Stops automatic retries before Stripe may discard its idempotency key.</summary>
    [Fact]
    public async Task Claim_RequiresReconciliationOutsideSafeRetryWindow()
    {
        var accountId = await CreateAccountAsync();
        var operationId = Guid.NewGuid();
        var clock = new TestClock();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), clock);
        await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, operationId, "customer", CancellationToken.None);

        clock.Now += TimeSpan.FromHours(23);

        var result = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, operationId, "customer", CancellationToken.None);
        Assert.Equal(ExternalOperationClaimStatus.NeedsReconciliation, result.Status);
    }

    /// <summary>Rolls back completion when the payer already has a different customer.</summary>
    [Fact]
    public async Task Complete_DoesNotOverwriteAnotherCustomer()
    {
        var accountId = await CreateAccountAsync();
        var existingReference = $"cus_{Guid.NewGuid():N}";
        var operationId = Guid.NewGuid();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), new TestClock());
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, operationId, "customer", CancellationToken.None);
        await using (var context = fixture.CreateContext())
        {
            var account = await context.BillingAccounts.SingleAsync(item => item.Id == accountId);
            account.CustomerReference = existingReference;
            await context.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => journal.CompleteAsync(accountId, ExternalOperationKind.Customer,
            operationId, claim.LeaseId!.Value, $"cus_{Guid.NewGuid():N}", null, CancellationToken.None));

        await using var verify = fixture.CreateContext();
        Assert.Equal(existingReference, (await verify.BillingAccounts.SingleAsync(item => item.Id == accountId)).CustomerReference);
        Assert.Null((await verify.Set<ExternalOperationRecord>().SingleAsync(item => item.BillingAccountId == accountId)).ResultReference);
    }

    /// <summary>Fails closed when a recorded customer is later changed outside the journal.</summary>
    [Fact]
    public async Task Claim_RejectsDivergentCustomerAssociation()
    {
        var accountId = await CreateAccountAsync();
        var operationId = Guid.NewGuid();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), new TestClock());
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, operationId, "customer", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, operationId, claim.LeaseId!.Value,
            $"cus_{Guid.NewGuid():N}", null, CancellationToken.None));
        await using (var context = fixture.CreateContext())
        {
            var account = await context.BillingAccounts.SingleAsync(item => item.Id == accountId);
            account.CustomerReference = $"cus_{Guid.NewGuid():N}";
            await context.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => journal.ClaimAsync(accountId, ExternalOperationKind.Customer,
            operationId, "customer", CancellationToken.None));
    }

    /// <summary>Returns only a completed customer that agrees with the payer's persisted association.</summary>
    [Fact]
    public async Task FindCompletedCustomer_RequiresMatchingCompletedJournal()
    {
        var accountId = await CreateAccountAsync();
        var operationId = Guid.NewGuid();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), new TestClock());
        Assert.Null(await journal.FindCompletedCustomerAsync(accountId, CancellationToken.None));
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, operationId, "customer", CancellationToken.None);
        Assert.Null(await journal.FindCompletedCustomerAsync(accountId, CancellationToken.None));
        var customer = $"cus_{Guid.NewGuid():N}";
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, operationId, claim.LeaseId!.Value,
            customer, null, CancellationToken.None));
        Assert.Equal(customer, await journal.FindCompletedCustomerAsync(accountId, CancellationToken.None));
        await using (var context = fixture.CreateContext())
        {
            var account = await context.BillingAccounts.SingleAsync(item => item.Id == accountId);
            account.CustomerReference = $"cus_{Guid.NewGuid():N}";
            await context.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => journal.FindCompletedCustomerAsync(accountId, CancellationToken.None));
    }

    /// <summary>Returns a Checkout session only after its operation completes for the requested payer.</summary>
    [Fact]
    public async Task FindCompletedSession_ReturnsOnlyRecordedSessionForPayer()
    {
        var accountId = await CreateAccountAsync();
        var otherAccountId = await CreateAccountAsync();
        var operationId = Guid.NewGuid();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), new TestClock());
        Assert.Null(await journal.FindCompletedSessionAsync(accountId, CancellationToken.None));
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, operationId, "request", CancellationToken.None);
        Assert.Null(await journal.FindCompletedSessionAsync(accountId, CancellationToken.None));
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Checkout, operationId, claim.LeaseId!.Value,
            "cs_test_1", "https://checkout.stripe.com/c/pay/test", CancellationToken.None));
        Assert.Equal("cs_test_1", await journal.FindCompletedSessionAsync(accountId, CancellationToken.None));
        Assert.Null(await journal.FindCompletedSessionAsync(otherAccountId, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => journal.FindCompletedSessionAsync(Guid.Empty, CancellationToken.None));
    }

    private async Task<Guid> CreateAccountAsync()
    {
        var accountId = Guid.NewGuid();
        await using var context = fixture.CreateContext();
        context.BillingAccounts.Add(new BillingAccountRecord { Id = accountId, AuthorityOrganizationId = Guid.NewGuid() });
        await context.SaveChangesAsync();
        return accountId;
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
