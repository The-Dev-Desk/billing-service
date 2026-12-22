using Billing.Application.Authorization;
using Billing.Application.Features.BillingAccounts;
using Billing.Application.Payments;

namespace Billing.UnitTests.Payments;

/// <summary>Tests authorized reads of recorded Checkout sessions.</summary>
public sealed class CheckoutStatusServiceTests
{
    /// <summary>Uses the authorized customer's recorded session for a provider query.</summary>
    [Fact]
    public async Task Get_QueriesRecordedSessionForAuthorizedPayer()
    {
        var account = new BillingAccount(Guid.NewGuid(), Guid.NewGuid());
        var lookup = new TestLookup("cs_test_1");
        var provider = new TestProvider();
        var service = Service(account, true, "cus_test_1", lookup, provider);

        var result = await service.GetAsync(account.Id, "token", CancellationToken.None);

        Assert.Equal(new CheckoutSessionStatus("cs_test_1", "complete", "paid", "sub_test_1"), result);
        Assert.Equal(1, lookup.Calls);
        Assert.Equal(1, provider.Calls);
        Assert.Equal("cus_test_1", provider.Customer);
    }

    /// <summary>Never reads the session or provider when the payer is unauthorized.</summary>
    [Fact]
    public async Task Get_RejectsUnauthorizedPayerBeforeSessionLookup()
    {
        var account = new BillingAccount(Guid.NewGuid(), Guid.NewGuid());
        var lookup = new TestLookup("cs_test_1");
        var provider = new TestProvider();
        var service = Service(account, false, "cus_test_1", lookup, provider);

        await Assert.ThrowsAsync<BillingAccountAccessException>(() => service.GetAsync(account.Id, "token", CancellationToken.None));
        Assert.Equal(0, lookup.Calls);
        Assert.Equal(0, provider.Calls);
    }

    /// <summary>Does not query Stripe when no Checkout session has been recorded.</summary>
    [Fact]
    public async Task Get_ReturnsNullWhenNoSessionIsRecorded()
    {
        var account = new BillingAccount(Guid.NewGuid(), Guid.NewGuid());
        var lookup = new TestLookup(null);
        var provider = new TestProvider();
        var service = Service(account, true, "cus_test_1", lookup, provider);

        Assert.Null(await service.GetAsync(account.Id, "token", CancellationToken.None));
        Assert.Equal(1, lookup.Calls);
        Assert.Equal(0, provider.Calls);
    }

    /// <summary>Does not query a session until the provider customer is ready.</summary>
    [Fact]
    public async Task Get_RequiresCompletedCustomer()
    {
        var account = new BillingAccount(Guid.NewGuid(), Guid.NewGuid());
        var lookup = new TestLookup("cs_test_1");
        var provider = new TestProvider();
        var service = Service(account, true, null, lookup, provider);

        await Assert.ThrowsAsync<CustomerNotReadyException>(() => service.GetAsync(account.Id, "token", CancellationToken.None));
        Assert.Equal(0, lookup.Calls);
        Assert.Equal(0, provider.Calls);
    }

    private static CheckoutStatusService Service(BillingAccount account, bool authorized, string? customer, TestLookup lookup, TestProvider provider)
    {
        var accounts = new BillingAccountService(new TestAuthorizer(authorized), new TestStore(account));
        return new CheckoutStatusService(new BillingCustomerAccess(accounts, new TestJournal(customer)), lookup, provider);
    }

    private sealed class TestAuthorizer(bool authorized) : IOrganizationBillingAuthorizer
    {
        public Task<bool> IsOwnerWithTenantAccessAsync(Guid organizationId, string accessToken, CancellationToken cancellationToken) => Task.FromResult(authorized);
    }

    private sealed class TestStore(BillingAccount account) : IBillingAccountStore
    {
        public Task<BillingAccount?> GetOrCreateForAuthorityAsync(Guid organizationId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<BillingAccount?> FindAsync(Guid accountId, CancellationToken cancellationToken) => Task.FromResult(accountId == account.Id ? account : null);
        public Task<BillingAccount?> FindByOrganizationAsync(Guid organizationId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> IsLinkedAsync(Guid accountId, Guid organizationId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<BillingOrganizationPage> ListOrganizationsAsync(Guid accountId, Guid? after, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<OrganizationLinkResult> LinkAsync(Guid accountId, Guid organizationId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class TestJournal(string? customer) : IExternalOperationJournal
    {
        public Task<string?> FindCompletedCustomerAsync(Guid accountId, CancellationToken cancellationToken) => Task.FromResult(customer);
        public Task<ExternalOperationClaim> ClaimAsync(Guid accountId, ExternalOperationKind kind, Guid operationId, string requestData, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ExternalOperationClaim> ClaimExistingCheckoutAsync(Guid accountId, Guid operationId, string requestData, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> ReleaseCheckoutBeforeProviderCallAsync(Guid accountId, Guid operationId, Guid leaseId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> CompleteAsync(Guid accountId, ExternalOperationKind kind, Guid operationId, Guid leaseId, string resultReference, string? resultUrl, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class TestLookup(string? reference) : ICheckoutSessionLookup
    {
        public int Calls { get; private set; }
        public Task<string?> FindCompletedSessionAsync(Guid accountId, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(reference);
        }
    }

    private sealed class TestProvider : ICheckoutStatusSource
    {
        public int Calls { get; private set; }
        public string? Customer { get; private set; }
        public Task<CheckoutSessionStatus> GetAsync(string reference, string customerReference, CancellationToken cancellationToken)
        {
            Calls++;
            Customer = customerReference;
            return Task.FromResult(new CheckoutSessionStatus(reference, "complete", "paid", "sub_test_1"));
        }
    }
}
