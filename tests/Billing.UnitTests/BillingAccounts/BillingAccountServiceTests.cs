using Billing.Application.Authorization;
using Billing.Application.Features.BillingAccounts;

namespace Billing.UnitTests.BillingAccounts;

/// <summary>Tests payer access and shared-organization authorization.</summary>
public sealed class BillingAccountServiceTests
{
    /// <summary>Does not create an account when Identity denies ownership.</summary>
    [Fact]
    public async Task GetOrCreate_RequiresOrganizationOwnership()
    {
        var authorizer = new FakeAuthorizer();
        var store = new FakeStore();
        var service = new BillingAccountService(authorizer, store);

        await Assert.ThrowsAsync<BillingAccountAccessException>(() => service.GetOrCreateAsync(Guid.NewGuid(), "token", CancellationToken.None));
        Assert.Equal(0, store.CreateCalls);
    }

    /// <summary>Requires ownership of both the payer authority and the organization being linked.</summary>
    [Fact]
    public async Task Link_RequiresAuthorityOverBothOrganizations()
    {
        var authority = Guid.NewGuid();
        var target = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var authorizer = new FakeAuthorizer(authority);
        var store = new FakeStore { Existing = account };
        var service = new BillingAccountService(authorizer, store);

        await Assert.ThrowsAsync<BillingAccountAccessException>(() => service.LinkAsync(account.Id, target, "token", CancellationToken.None));
        Assert.Equal(new[] { authority, target }, authorizer.Calls);
        Assert.Equal(0, store.LinkCalls);
    }

    /// <summary>Requires the payer authority and ownership of each organization before disclosing a page.</summary>
    [Fact]
    public async Task ListOrganizations_RequiresAuthorityOverEveryReturnedOrganization()
    {
        var authority = Guid.NewGuid();
        var target = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var page = new BillingOrganizationPage([authority, target], null);
        var store = new FakeStore { Existing = account, Page = page };
        var denied = new BillingAccountService(new FakeAuthorizer(authority), store);
        await Assert.ThrowsAsync<BillingAccountAccessException>(() => denied.ListOrganizationsAsync(account.Id, null, "token", CancellationToken.None));
        var allowed = new BillingAccountService(new FakeAuthorizer(authority, target), store);
        Assert.Equal(page, await allowed.ListOrganizationsAsync(account.Id, null, "token", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => allowed.ListOrganizationsAsync(account.Id, Guid.Empty, "token", CancellationToken.None));
    }

    /// <summary>Finds a shared payer only when the caller owns both the requested organization and its payer authority.</summary>
    [Fact]
    public async Task FindByOrganization_RequiresBothOwnersAndDoesNotCreate()
    {
        var authority = Guid.NewGuid();
        var target = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var store = new FakeStore { Existing = account };
        var unauthorized = new BillingAccountService(new FakeAuthorizer(authority), store);
        await Assert.ThrowsAsync<BillingAccountAccessException>(() => unauthorized.FindByOrganizationAsync(target, "token", CancellationToken.None));
        Assert.Equal(0, store.OrganizationFindCalls);
        var targetOnly = new FakeAuthorizer(target);
        await Assert.ThrowsAsync<BillingAccountAccessException>(() => new BillingAccountService(targetOnly, store)
            .FindByOrganizationAsync(target, "token", CancellationToken.None));
        Assert.Equal(new[] { target, authority }, targetOnly.Calls);
        var both = new FakeAuthorizer(target, authority);
        Assert.Equal(account, await new BillingAccountService(both, store).FindByOrganizationAsync(target, "token", CancellationToken.None));
        Assert.Equal(new[] { target, authority }, both.Calls);
        Assert.Equal(0, store.CreateCalls);
        Assert.Equal(0, store.LinkCalls);
        await Assert.ThrowsAsync<ArgumentException>(() => new BillingAccountService(both, store)
            .FindByOrganizationAsync(Guid.Empty, "token", CancellationToken.None));
    }

    /// <summary>Returns no payer for an unlinked owned organization and checks an authority organization only once.</summary>
    [Fact]
    public async Task FindByOrganization_ReturnsOnlyExistingAssociations()
    {
        var authority = Guid.NewGuid();
        var authorizer = new FakeAuthorizer(authority);
        var store = new FakeStore();
        var service = new BillingAccountService(authorizer, store);
        Assert.Null(await service.FindByOrganizationAsync(authority, "token", CancellationToken.None));
        store.Existing = new BillingAccount(Guid.NewGuid(), authority);
        authorizer.Calls.Clear();
        Assert.Equal(store.Existing, await service.FindByOrganizationAsync(authority, "token", CancellationToken.None));
        Assert.Equal(new[] { authority }, authorizer.Calls);
        Assert.Equal(0, store.CreateCalls);
    }

    /// <summary>Links an organization after checking both owners.</summary>
    [Fact]
    public async Task Link_AllowsCallerWhoOwnsBothOrganizations()
    {
        var authority = Guid.NewGuid();
        var target = Guid.NewGuid();
        var account = new BillingAccount(Guid.NewGuid(), authority);
        var authorizer = new FakeAuthorizer(authority, target);
        var store = new FakeStore { Existing = account, LinkResult = OrganizationLinkResult.Linked };
        var service = new BillingAccountService(authorizer, store);

        var result = await service.LinkAsync(account.Id, target, "token", CancellationToken.None);

        Assert.Equal(OrganizationLinkResult.Linked, result);
        Assert.Equal(new[] { authority, target }, authorizer.Calls);
        Assert.Equal(1, store.LinkCalls);
    }

    /// <summary>Reports a conflict instead of returning another payer's identity.</summary>
    [Fact]
    public async Task GetOrCreate_RejectsOrganizationLinkedElsewhere()
    {
        var authority = Guid.NewGuid();
        var authorizer = new FakeAuthorizer(authority);
        var store = new FakeStore();
        var service = new BillingAccountService(authorizer, store);

        await Assert.ThrowsAsync<BillingAccountConflictException>(() => service.GetOrCreateAsync(authority, "token", CancellationToken.None));
        Assert.Equal(1, store.CreateCalls);
    }

    /// <summary>Returns the same inaccessible error for missing and unauthorized accounts.</summary>
    [Fact]
    public async Task Link_RejectsMissingOrUnauthorizedPayer()
    {
        var account = new BillingAccount(Guid.NewGuid(), Guid.NewGuid());
        var authorizer = new FakeAuthorizer();
        var store = new FakeStore();
        var service = new BillingAccountService(authorizer, store);

        await Assert.ThrowsAsync<BillingAccountAccessException>(() => service.LinkAsync(account.Id, Guid.NewGuid(), "token", CancellationToken.None));
        store.Existing = account;
        await Assert.ThrowsAsync<BillingAccountAccessException>(() => service.LinkAsync(account.Id, Guid.NewGuid(), "token", CancellationToken.None));
        Assert.Equal(0, store.LinkCalls);
    }

    private sealed class FakeAuthorizer(params Guid[] allowed) : IOrganizationBillingAuthorizer
    {
        public List<Guid> Calls { get; } = [];

        public Task<bool> IsOwnerWithTenantAccessAsync(Guid organizationId, string accessToken, CancellationToken cancellationToken)
        {
            Calls.Add(organizationId);
            return Task.FromResult(allowed.Contains(organizationId));
        }
    }

    private sealed class FakeStore : IBillingAccountStore
    {
        public BillingAccount? Existing { get; set; }
        public int CreateCalls { get; private set; }
        public int OrganizationFindCalls { get; private set; }
        public int LinkCalls { get; private set; }
        public OrganizationLinkResult LinkResult { get; set; }
        public BillingOrganizationPage Page { get; set; } = new([], null);

        public Task<BillingAccount?> GetOrCreateForAuthorityAsync(Guid organizationId, CancellationToken cancellationToken)
        {
            CreateCalls++;
            return Task.FromResult(Existing);
        }

        public Task<BillingAccount?> FindAsync(Guid accountId, CancellationToken cancellationToken) => Task.FromResult(Existing);

        public Task<BillingAccount?> FindByOrganizationAsync(Guid organizationId, CancellationToken cancellationToken)
        {
            OrganizationFindCalls++;
            return Task.FromResult(Existing);
        }

        public Task<bool> IsLinkedAsync(Guid accountId, Guid organizationId, CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<BillingOrganizationPage> ListOrganizationsAsync(Guid accountId, Guid? after, CancellationToken cancellationToken) => Task.FromResult(Page);

        public Task<OrganizationLinkResult> LinkAsync(Guid accountId, Guid organizationId, CancellationToken cancellationToken)
        {
            LinkCalls++;
            return Task.FromResult(LinkResult);
        }
    }
}
