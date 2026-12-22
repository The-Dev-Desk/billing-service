using Billing.Application.Authorization;
using Billing.Application.Features.BillingAccounts;
using Billing.Application.Payments;

namespace Billing.UnitTests.Payments;

/// <summary>Tests authorization and inputs for restricted cancellation sessions.</summary>
public sealed class CancellationPortalServiceTests
{
    /// <summary>Passes the authorized payer's customer and requested subscription to the gateway.</summary>
    [Fact]
    public async Task Create_UsesAuthorizedCustomerAndServerSettings()
    {
        var account = new BillingAccount(Guid.NewGuid(), Guid.NewGuid());
        var gateway = new TestGateway();
        var service = Service(account, true, "cus_test_1", gateway);

        var session = await service.CreateAsync(account.Id, "sub_test_1", "token", CancellationToken.None);

        Assert.Equal("bps_test_1", session.Reference);
        Assert.Equal(account.Id, gateway.AccountId);
        Assert.NotEqual(Guid.Empty, gateway.OperationId);
        Assert.Equal("cus_test_1", gateway.Customer);
        Assert.Equal("sub_test_1", gateway.Subscription);
        Assert.Equal("bpc_test_1", gateway.Configuration);
        Assert.Equal(new Uri("https://app.example.test/billing"), gateway.ReturnUrl);
    }

    /// <summary>Does not call the provider for an unauthorized payer.</summary>
    [Fact]
    public async Task Create_RejectsUnauthorizedPayer()
    {
        var account = new BillingAccount(Guid.NewGuid(), Guid.NewGuid());
        var gateway = new TestGateway();
        var service = Service(account, false, "cus_test_1", gateway);
        await Assert.ThrowsAsync<BillingAccountAccessException>(() => service.CreateAsync(account.Id, "sub_test_1", "token", CancellationToken.None));
        Assert.Equal(0, gateway.Calls);
    }

    /// <summary>Requires a recorded customer and a valid subscription before calling the provider.</summary>
    [Fact]
    public async Task Create_RejectsUnreadyCustomerAndInvalidSubscription()
    {
        var account = new BillingAccount(Guid.NewGuid(), Guid.NewGuid());
        var gateway = new TestGateway();
        var service = Service(account, true, null, gateway);
        await Assert.ThrowsAsync<CustomerNotReadyException>(() => service.CreateAsync(account.Id, "sub_test_1", "token", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(account.Id, "sub_bad/value", "token", CancellationToken.None));
        Assert.Equal(0, gateway.Calls);
    }

    private static CancellationPortalService Service(BillingAccount account, bool authorized, string? customer, TestGateway gateway)
    {
        var accounts = new BillingAccountService(new TestAuthorizer(authorized), new TestStore(account));
        return new CancellationPortalService(new BillingCustomerAccess(accounts, new TestJournal(customer)), gateway,
            new CancellationPortalSettings("bpc_test_1", new Uri("https://app.example.test/billing")));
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

    private sealed class TestGateway : ISubscriptionCancellationGateway
    {
        public int Calls { get; private set; }
        public Guid AccountId { get; private set; }
        public Guid OperationId { get; private set; }
        public string? Customer { get; private set; }
        public string? Subscription { get; private set; }
        public string? Configuration { get; private set; }
        public Uri? ReturnUrl { get; private set; }

        public Task<HostedSession> CreateAsync(Guid accountId, Guid operationId, string customerReference, string subscriptionReference,
            string configurationReference, Uri returnUrl, CancellationToken cancellationToken)
        {
            Calls++;
            AccountId = accountId;
            OperationId = operationId;
            Customer = customerReference;
            Subscription = subscriptionReference;
            Configuration = configurationReference;
            ReturnUrl = returnUrl;
            return Task.FromResult(new HostedSession("bps_test_1", new Uri("https://billing.stripe.com/p/session/test")));
        }
    }
}
