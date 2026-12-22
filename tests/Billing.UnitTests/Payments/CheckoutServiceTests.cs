using Billing.Application.Authorization;
using Billing.Application.Features.BillingAccounts;
using Billing.Application.Payments;
using Billing.Domain.Subscriptions;

namespace Billing.UnitTests.Payments;

/// <summary>Tests checkout authorization, server-side prices, and operation replay.</summary>
public sealed class CheckoutServiceTests
{
    /// <summary>Resolves prices on the server and replays an identical purchase in any input order.</summary>
    [Fact]
    public async Task Start_UsesConfiguredPricesAndReplaysSession()
    {
        var authority = Guid.NewGuid();
        var other = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var store = new TestStore(account, authority, other);
        var gateway = new TestGateway();
        var service = Service(store, new TestAuthorizer(authority, other), new TestJournal(), gateway);
        var operation = Guid.NewGuid();
        var purchases = new[] { new ModulePurchase(other, "reports", 3), new ModulePurchase(authority, "dashboard", 2) };

        var first = await service.StartAsync(account.Id, operation, purchases, "token", CancellationToken.None);
        var replay = await service.StartAsync(account.Id, operation, purchases.Reverse(), "token", CancellationToken.None);

        Assert.Equal(first, replay);
        Assert.Equal(1, gateway.CustomerCalls);
        Assert.Equal(1, gateway.CheckoutCalls);
        Assert.Contains(gateway.LastCheckout!.Items, item => item.PriceReference == "price_reports" && item.Quantity == 3);
        Assert.Contains(gateway.LastCheckout.Items, item => item.PriceReference == "price_dashboard" && item.Quantity == 2);
    }

    /// <summary>Combines the same price across organizations without losing large seat totals.</summary>
    [Fact]
    public async Task Start_AggregatesSharedPriceAcrossOrganizations()
    {
        var authority = Guid.NewGuid();
        var other = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var gateway = new TestGateway();
        var validator = new TestPriceValidator();
        var service = Service(new TestStore(account, authority, other), new TestAuthorizer(authority, other), new TestJournal(), gateway, validator);

        await service.StartAsync(account.Id, Guid.NewGuid(),
            [new ModulePurchase(authority, "reports", int.MaxValue), new ModulePurchase(other, "reports", 1)],
            "token", CancellationToken.None);

        var line = Assert.Single(gateway.LastCheckout!.Items);
        Assert.Equal("price_reports", line.PriceReference);
        Assert.Equal((long)int.MaxValue + 1, line.Quantity);
        Assert.Equal("price_reports", Assert.Single(validator.LastReferences!));
    }

    /// <summary>Rejects unlinked or unauthorized organizations before any provider call.</summary>
    [Fact]
    public async Task Start_RejectsUnlinkedOrUnauthorizedOrganizations()
    {
        var authority = Guid.NewGuid();
        var other = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var gateway = new TestGateway();
        var purchases = new[] { new ModulePurchase(other, "reports", 1) };
        var unlinked = Service(new TestStore(account, authority), new TestAuthorizer(authority, other), new TestJournal(), gateway);
        var unauthorized = Service(new TestStore(account, authority, other), new TestAuthorizer(authority), new TestJournal(), gateway);

        await Assert.ThrowsAsync<BillingAccountAccessException>(() => unlinked.StartAsync(account.Id, Guid.NewGuid(), purchases, "token", CancellationToken.None));
        await Assert.ThrowsAsync<BillingAccountAccessException>(() => unauthorized.StartAsync(account.Id, Guid.NewGuid(), purchases, "token", CancellationToken.None));
        Assert.Equal(0, gateway.CustomerCalls);
        Assert.Equal(0, gateway.CheckoutCalls);
    }

    /// <summary>Does not allow callers to select an unconfigured module price.</summary>
    [Fact]
    public async Task Start_RejectsUnknownModuleBeforeProviderCall()
    {
        var authority = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var gateway = new TestGateway();
        var service = Service(new TestStore(account, authority), new TestAuthorizer(authority), new TestJournal(), gateway);

        await Assert.ThrowsAsync<ModuleNotAvailableException>(() => service.StartAsync(account.Id, Guid.NewGuid(),
            [new ModulePurchase(authority, "unconfigured", 1)], "token", CancellationToken.None));
        Assert.Equal(0, gateway.CustomerCalls);
    }

    /// <summary>Rejects changed seats or a new operation after a checkout has already been recorded.</summary>
    [Fact]
    public async Task Start_RejectsConflictingAttempts()
    {
        var authority = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var gateway = new TestGateway();
        var service = Service(new TestStore(account, authority), new TestAuthorizer(authority), new TestJournal(), gateway);
        var operation = Guid.NewGuid();
        await service.StartAsync(account.Id, operation, [new ModulePurchase(authority, "reports", 1)], "token", CancellationToken.None);

        var changed = await Assert.ThrowsAsync<PaymentOperationException>(() => service.StartAsync(account.Id, operation,
            [new ModulePurchase(authority, "reports", 2)], "token", CancellationToken.None));
        var newAttempt = await Assert.ThrowsAsync<PaymentOperationException>(() => service.StartAsync(account.Id, Guid.NewGuid(),
            [new ModulePurchase(authority, "reports", 1)], "token", CancellationToken.None));
        Assert.Equal(ExternalOperationClaimStatus.Conflict, changed.Status);
        Assert.Equal(ExternalOperationClaimStatus.Conflict, newAttempt.Status);
        Assert.Equal(1, gateway.CheckoutCalls);
    }

    /// <summary>Allows a retry when the replacement safety read times out before a replacement is claimed.</summary>
    [Fact]
    public async Task Replace_TimeoutBeforeClaimDoesNotStartReplacement()
    {
        var authority = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var gateway = new TestGateway();
        var validator = new TestReplacementValidator { Timeout = true };
        var service = Service(new TestStore(account, authority), new TestAuthorizer(authority), new TestJournal(), gateway,
            replacementValidator: validator);
        var purchases = new[] { new ModulePurchase(authority, "reports", 1) };
        var original = await service.StartAsync(account.Id, Guid.NewGuid(), purchases, "token", CancellationToken.None);
        var operation = Guid.NewGuid();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ReplaceAsync(account.Id, operation, purchases,
            "token", original.Reference, CancellationToken.None));
        Assert.Equal(1, gateway.CheckoutCalls);
        validator.Timeout = false;
        var replacement = await service.ReplaceAsync(account.Id, operation, purchases, "token", original.Reference, CancellationToken.None);

        Assert.Equal("cs_test_2", replacement.Reference);
        Assert.Equal(2, gateway.CheckoutCalls);
        Assert.Equal(2, validator.Calls);
    }

    /// <summary>Reports a busy operation when another owner holds the Checkout lease.</summary>
    [Fact]
    public async Task Start_ReportsBusyWhenPriceFailureCannotReleaseLease()
    {
        var authority = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var journal = new TestJournal { FailRelease = true };
        var gateway = new TestGateway();
        var service = Service(new TestStore(account, authority), new TestAuthorizer(authority), journal, gateway, new TestPriceValidator { Fail = true });

        var error = await Assert.ThrowsAsync<PaymentOperationException>(() => service.StartAsync(account.Id, Guid.NewGuid(),
            [new ModulePurchase(authority, "reports", 1)], "token", CancellationToken.None));
        Assert.Equal(ExternalOperationClaimStatus.Busy, error.Status);
        Assert.Equal(0, gateway.CheckoutCalls);
    }

    /// <summary>Rejects incompatible provider prices before creating a Checkout session.</summary>
    [Fact]
    public async Task Start_RejectsIncompatibleProviderPrices()
    {
        var authority = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var gateway = new TestGateway();
        var validator = new TestPriceValidator { Fail = true };
        var service = Service(new TestStore(account, authority), new TestAuthorizer(authority), new TestJournal(), gateway, validator);
        var operation = Guid.NewGuid();
        var purchases = new[] { new ModulePurchase(authority, "reports", 1) };

        await Assert.ThrowsAsync<CheckoutPriceConfigurationException>(() => service.StartAsync(account.Id, operation, purchases, "token", CancellationToken.None));
        Assert.Equal(1, validator.Calls);
        Assert.Equal(0, gateway.CheckoutCalls);
        validator.Fail = false;
        var session = await service.StartAsync(account.Id, operation, purchases, "token", CancellationToken.None);
        Assert.Equal("cs_test_1", session.Reference);
        Assert.Equal(1, gateway.CustomerCalls);
        Assert.Equal(1, gateway.CheckoutCalls);
    }

    /// <summary>Keeps the lease when a Checkout provider call has an uncertain outcome.</summary>
    [Fact]
    public async Task Start_DoesNotReleaseLeaseAfterProviderFailure()
    {
        var authority = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var gateway = new TestGateway { FailCheckout = true };
        var service = Service(new TestStore(account, authority), new TestAuthorizer(authority), new TestJournal(), gateway);
        var operation = Guid.NewGuid();
        var purchases = new[] { new ModulePurchase(authority, "reports", 1) };

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(account.Id, operation, purchases, "token", CancellationToken.None));
        var retry = await Assert.ThrowsAsync<PaymentOperationException>(() => service.StartAsync(account.Id, operation, purchases, "token", CancellationToken.None));
        Assert.Equal(ExternalOperationClaimStatus.Busy, retry.Status);
        Assert.Equal(1, gateway.CheckoutCalls);
    }

    /// <summary>Replays a completed session without depending on current provider price availability.</summary>
    [Fact]
    public async Task Start_ReplaysCompletedSessionWithoutRevalidatingPrices()
    {
        var authority = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var gateway = new TestGateway();
        var validator = new TestPriceValidator();
        var service = Service(new TestStore(account, authority), new TestAuthorizer(authority), new TestJournal(), gateway, validator);
        var operation = Guid.NewGuid();
        var items = new[] { new ModulePurchase(authority, "reports", 1) };
        var first = await service.StartAsync(account.Id, operation, items, "token", CancellationToken.None);
        validator.Fail = true;

        var replay = await service.StartAsync(account.Id, operation, items, "token", CancellationToken.None);

        Assert.Equal(first, replay);
        Assert.Equal(1, validator.Calls);
        Assert.Equal(1, gateway.CheckoutCalls);
    }

    /// <summary>Replaces an expired Checkout session exactly once and replays its replacement.</summary>
    [Fact]
    public async Task Replace_UsesNewOperationAndReplaysReplacement()
    {
        var authority = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var journal = new TestJournal();
        var gateway = new TestGateway();
        var service = Service(new TestStore(account, authority), new TestAuthorizer(authority), journal, gateway);
        var purchases = new[] { new ModulePurchase(authority, "reports", 1) };
        var first = await service.StartAsync(account.Id, Guid.NewGuid(), purchases, "token", CancellationToken.None);
        var replacementId = Guid.NewGuid();
        var replacement = await service.ReplaceAsync(account.Id, replacementId, purchases, "token", first.Reference, CancellationToken.None);
        var replay = await service.ReplaceAsync(account.Id, replacementId, purchases, "token", first.Reference, CancellationToken.None);

        Assert.Equal("cs_test_2", replacement.Reference);
        Assert.Equal(replacement, replay);
        Assert.Equal(1, gateway.CustomerCalls);
        Assert.Equal(2, gateway.CheckoutCalls);
        var error = await Assert.ThrowsAsync<PaymentOperationException>(() => service.ReplaceAsync(account.Id, Guid.NewGuid(),
            purchases, "token", first.Reference, CancellationToken.None));
        Assert.Equal(ExternalOperationClaimStatus.Conflict, error.Status);
    }

    /// <summary>Refuses a replacement when the provider cannot establish that the previous session is safe.</summary>
    [Fact]
    public async Task Replace_RejectsUnsafePreviousSession()
    {
        var authority = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var journal = new TestJournal();
        var gateway = new TestGateway();
        var store = new TestStore(account, authority);
        var authorizer = new TestAuthorizer(authority);
        var service = Service(store, authorizer, journal, gateway, replacementValidator: new TestReplacementValidator { Fail = true });
        var purchases = new[] { new ModulePurchase(authority, "reports", 1) };
        var first = await service.StartAsync(account.Id, Guid.NewGuid(), purchases, "token", CancellationToken.None);
        await Assert.ThrowsAsync<PaymentOperationException>(() => service.ReplaceAsync(account.Id, Guid.NewGuid(), purchases,
            "token", first.Reference, CancellationToken.None));
        Assert.Equal(1, gateway.CheckoutCalls);
    }

    /// <summary>Keeps the replacement lease when the provider outcome is uncertain.</summary>
    [Fact]
    public async Task Replace_DoesNotReleaseAfterUncertainProviderCall()
    {
        var authority = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var gateway = new TestGateway();
        var service = Service(new TestStore(account, authority), new TestAuthorizer(authority), new TestJournal(), gateway);
        var purchases = new[] { new ModulePurchase(authority, "reports", 1) };
        var first = await service.StartAsync(account.Id, Guid.NewGuid(), purchases, "token", CancellationToken.None);
        gateway.FailCheckout = true;
        var operation = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReplaceAsync(account.Id, operation, purchases, "token", first.Reference, CancellationToken.None));
        var retry = await Assert.ThrowsAsync<PaymentOperationException>(() => service.ReplaceAsync(account.Id, operation, purchases, "token", first.Reference, CancellationToken.None));
        Assert.Equal(ExternalOperationClaimStatus.Busy, retry.Status);
        Assert.Equal(2, gateway.CheckoutCalls);
    }

    /// <summary>Checks authority for each selected organization before validating or replacing a session.</summary>
    [Fact]
    public async Task Replace_RejectsUnauthorizedOrganization()
    {
        var authority = Guid.NewGuid();
        var target = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var gateway = new TestGateway();
        var validator = new TestReplacementValidator();
        var service = Service(new TestStore(account, authority, target), new TestAuthorizer(authority), new TestJournal(), gateway,
            replacementValidator: validator);
        await Assert.ThrowsAsync<BillingAccountAccessException>(() => service.ReplaceAsync(account.Id, Guid.NewGuid(),
            [new ModulePurchase(target, "reports", 1)], "token", "cs_test_1", CancellationToken.None));
        Assert.Equal(0, validator.Calls);
        Assert.Equal(0, gateway.CustomerCalls);
    }

    private static CheckoutService Service(TestStore store, TestAuthorizer authorizer, TestJournal journal, TestGateway gateway,
        TestPriceValidator? validator = null, TestReplacementValidator? replacementValidator = null) =>
        new(store, authorizer, new BillingAccountService(authorizer, store), journal, gateway, new CheckoutCatalog(new Dictionary<string, string>
        {
            ["reports"] = "price_reports",
            ["dashboard"] = "price_dashboard"
        }, new Uri("https://app.example.test/success"), new Uri("https://app.example.test/cancel")), validator ?? new TestPriceValidator(),
            journal, replacementValidator ?? new TestReplacementValidator());

    private sealed class TestReplacementValidator : ICheckoutReplacementValidator
    {
        public bool Fail { get; set; }
        public bool Timeout { get; set; }
        public int Calls { get; private set; }
        public Task EnsureReplaceableAsync(string reference, string customerReference, CancellationToken cancellationToken)
        {
            Calls++;
            if (Fail)
                throw new PaymentOperationException(ExternalOperationClaimStatus.Conflict);
            if (Timeout)
                throw new OperationCanceledException("Test provider timeout.");
            return Task.CompletedTask;
        }
    }

    private sealed class TestPriceValidator : ICheckoutPriceValidator
    {
        public int Calls { get; private set; }
        public bool Fail { get; set; }
        public IReadOnlyCollection<string>? LastReferences { get; private set; }

        public Task ValidateAsync(IReadOnlyCollection<string> priceReferences, CancellationToken cancellationToken)
        {
            Calls++;
            LastReferences = priceReferences;
            if (Fail)
                throw new CheckoutPriceConfigurationException();
            return Task.CompletedTask;
        }
    }

    private sealed class TestAuthorizer(params Guid[] allowed) : IOrganizationBillingAuthorizer
    {
        public Task<bool> IsOwnerWithTenantAccessAsync(Guid organizationId, string accessToken, CancellationToken cancellationToken) =>
            Task.FromResult(allowed.Contains(organizationId));
    }

    private sealed class TestStore(BillingAccount account, params Guid[] linked) : IBillingAccountStore
    {
        public Task<BillingAccount?> GetOrCreateForAuthorityAsync(Guid organizationId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<BillingAccount?> FindAsync(Guid accountId, CancellationToken cancellationToken) => Task.FromResult(accountId == account.Id ? account : null);
        public Task<BillingAccount?> FindByOrganizationAsync(Guid organizationId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> IsLinkedAsync(Guid accountId, Guid organizationId, CancellationToken cancellationToken) => Task.FromResult(accountId == account.Id && linked.Contains(organizationId));
        public Task<BillingOrganizationPage> ListOrganizationsAsync(Guid accountId, Guid? after, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<OrganizationLinkResult> LinkAsync(Guid accountId, Guid organizationId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class TestGateway : IPaymentGateway
    {
        public int CustomerCalls { get; private set; }
        public int CheckoutCalls { get; private set; }
        public bool FailCheckout { get; set; }
        public CheckoutRequest? LastCheckout { get; private set; }
        public Task<string> CreateCustomerAsync(Guid billingAccountId, Guid operationId, CancellationToken cancellationToken)
        {
            CustomerCalls++;
            return Task.FromResult("cus_test_1");
        }
        public Task<HostedSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken)
        {
            CheckoutCalls++;
            LastCheckout = request;
            if (FailCheckout)
                throw new InvalidOperationException("The provider outcome is unknown.");
            return Task.FromResult(new HostedSession($"cs_test_{CheckoutCalls}", new Uri("https://checkout.stripe.com/c/pay/test")));
        }
        public Task<HostedSession> CreatePortalAsync(Guid billingAccountId, Guid operationId, string customerReference,
            string portalConfigurationReference, Uri returnUrl, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class TestJournal : IExternalOperationJournal, ICheckoutReplacementJournal
    {
        private readonly Dictionary<(Guid, ExternalOperationKind), Entry> entries = [];
        public bool FailRelease { get; set; }

        public Task<string?> FindCompletedCustomerAsync(Guid accountId, CancellationToken cancellationToken) =>
            Task.FromResult(entries.TryGetValue((accountId, ExternalOperationKind.Customer), out var entry) ? entry.Reference : null);

        public Task<ExternalOperationClaim> ClaimExistingCheckoutAsync(Guid accountId, Guid operationId, string requestData, CancellationToken cancellationToken) =>
            entries.ContainsKey((accountId, ExternalOperationKind.Checkout))
                ? ClaimAsync(accountId, ExternalOperationKind.Checkout, operationId, requestData, cancellationToken)
                : Task.FromResult(new ExternalOperationClaim(ExternalOperationClaimStatus.Conflict));

        public Task<ExternalOperationClaim> ClaimReplacementAsync(Guid accountId, string previousReference, Guid operationId, string requestData,
            CancellationToken cancellationToken)
        {
            var key = (accountId, ExternalOperationKind.Checkout);
            if (!entries.TryGetValue(key, out var entry))
                return Task.FromResult(new ExternalOperationClaim(ExternalOperationClaimStatus.Conflict));
            if (entry.OperationId == operationId)
                return ClaimAsync(accountId, ExternalOperationKind.Checkout, operationId, requestData, cancellationToken);
            if (entry.Reference != previousReference)
                return Task.FromResult(new ExternalOperationClaim(ExternalOperationClaimStatus.Conflict));
            entries[key] = new Entry(operationId, requestData, Guid.NewGuid());
            return Task.FromResult(new ExternalOperationClaim(ExternalOperationClaimStatus.Acquired, entries[key].LeaseId));
        }

        public Task<ExternalOperationClaim> ClaimAsync(Guid accountId, ExternalOperationKind kind, Guid operationId, string requestData, CancellationToken cancellationToken)
        {
            var key = (accountId, kind);
            if (!entries.TryGetValue(key, out var entry))
            {
                entry = new Entry(operationId, requestData, Guid.NewGuid());
                entries.Add(key, entry);
                return Task.FromResult(new ExternalOperationClaim(ExternalOperationClaimStatus.Acquired, entry.LeaseId));
            }
            if (entry.OperationId != operationId || entry.RequestData != requestData)
                return Task.FromResult(new ExternalOperationClaim(ExternalOperationClaimStatus.Conflict));
            if (entry.Reference is null && entry.LeaseId is null)
            {
                entry.LeaseId = Guid.NewGuid();
                return Task.FromResult(new ExternalOperationClaim(ExternalOperationClaimStatus.Acquired, entry.LeaseId));
            }
            return Task.FromResult(entry.Reference is null
                ? new ExternalOperationClaim(ExternalOperationClaimStatus.Busy)
                : new ExternalOperationClaim(ExternalOperationClaimStatus.Completed, ResultReference: entry.Reference, ResultUrl: entry.Url));
        }

        public Task<bool> ReleaseCheckoutBeforeProviderCallAsync(Guid accountId, Guid operationId, Guid leaseId, CancellationToken cancellationToken)
        {
            var entry = entries[(accountId, ExternalOperationKind.Checkout)];
            if (FailRelease || entry.OperationId != operationId || entry.LeaseId != leaseId || entry.Reference is not null)
                return Task.FromResult(false);
            entry.LeaseId = null;
            return Task.FromResult(true);
        }

        public Task<bool> CompleteAsync(Guid accountId, ExternalOperationKind kind, Guid operationId, Guid leaseId,
            string resultReference, string? resultUrl, CancellationToken cancellationToken)
        {
            var entry = entries[(accountId, kind)];
            if (entry.OperationId != operationId || entry.LeaseId != leaseId)
                return Task.FromResult(false);
            entry.Reference = resultReference;
            entry.Url = resultUrl;
            return Task.FromResult(true);
        }

        private sealed class Entry(Guid operationId, string requestData, Guid leaseId)
        {
            public Guid OperationId { get; } = operationId;
            public string RequestData { get; } = requestData;
            public Guid? LeaseId { get; set; } = leaseId;
            public string? Reference { get; set; }
            public string? Url { get; set; }
        }
    }
}
