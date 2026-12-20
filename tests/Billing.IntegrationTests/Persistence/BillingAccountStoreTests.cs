using Billing.Application.Features.BillingAccounts;
using Billing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises payer association persistence under concurrency.</summary>
[Collection("BillingSql")]
public sealed class BillingAccountStoreTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates payer persistence tests.</summary>
    /// <param name="fixture">The migrated SQL Server fixture.</param>
    public BillingAccountStoreTests(SqlFixture fixture)
    {
        this.fixture = fixture;
    }

    /// <summary>Creates one payer when concurrent requests use the same authority organization.</summary>
    [Fact]
    public async Task GetOrCreate_ConcurrentlyCreatesOnePayer()
    {
        var authority = Guid.NewGuid();
        var store = new BillingAccountStore(fixture.CreateContextFactory());

        var results = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => store.GetOrCreateForAuthorityAsync(authority, CancellationToken.None)));

        var account = Assert.IsType<BillingAccount>(results[0]);
        Assert.All(results, result => Assert.Equal(account, result));
        await using var context = fixture.CreateContext();
        Assert.Equal(1, await context.BillingAccounts.CountAsync(item => item.AuthorityOrganizationId == authority));
        Assert.Equal(account.Id, (await context.BillingOrganizations.SingleAsync(item => item.OrganizationId == authority)).BillingAccountId);
    }

    /// <summary>Allows a payer to cover multiple organizations without disclosing it through another organization's creation request.</summary>
    [Fact]
    public async Task Link_UsesOnePayerAndPreventsIndependentCreation()
    {
        var authority = Guid.NewGuid();
        var secondOrganization = Guid.NewGuid();
        var store = new BillingAccountStore(fixture.CreateContextFactory());
        var account = Assert.IsType<BillingAccount>(await store.GetOrCreateForAuthorityAsync(authority, CancellationToken.None));

        Assert.Equal(OrganizationLinkResult.Linked, await store.LinkAsync(account.Id, secondOrganization, CancellationToken.None));
        Assert.Equal(OrganizationLinkResult.AlreadyLinked, await store.LinkAsync(account.Id, secondOrganization, CancellationToken.None));
        Assert.Null(await store.GetOrCreateForAuthorityAsync(secondOrganization, CancellationToken.None));
        Assert.Equal(account, await store.FindAsync(account.Id, CancellationToken.None));
    }

    /// <summary>Allows only one payer to win a concurrent link to an organization.</summary>
    [Fact]
    public async Task Link_ConcurrentPayersCannotShareOrganization()
    {
        var store = new BillingAccountStore(fixture.CreateContextFactory());
        var first = Assert.IsType<BillingAccount>(await store.GetOrCreateForAuthorityAsync(Guid.NewGuid(), CancellationToken.None));
        var second = Assert.IsType<BillingAccount>(await store.GetOrCreateForAuthorityAsync(Guid.NewGuid(), CancellationToken.None));
        var organizationId = Guid.NewGuid();

        var results = await Task.WhenAll(store.LinkAsync(first.Id, organizationId, CancellationToken.None),
            store.LinkAsync(second.Id, organizationId, CancellationToken.None));

        Assert.Contains(OrganizationLinkResult.Linked, results);
        Assert.Contains(OrganizationLinkResult.LinkedElsewhere, results);
        await using var context = fixture.CreateContext();
        Assert.Equal(1, await context.BillingOrganizations.CountAsync(item => item.OrganizationId == organizationId));
    }

    /// <summary>Returns every linked organization exactly once in bounded SQL-ordered pages.</summary>
    [Fact]
    public async Task ListOrganizations_UsesBoundedPayerScopedKeysetPages()
    {
        var store = new BillingAccountStore(fixture.CreateContextFactory());
        var account = Assert.IsType<BillingAccount>(await store.GetOrCreateForAuthorityAsync(Guid.NewGuid(), CancellationToken.None));
        var other = Assert.IsType<BillingAccount>(await store.GetOrCreateForAuthorityAsync(Guid.NewGuid(), CancellationToken.None));
        var additions = Enumerable.Range(0, 44).Select(_ => Guid.NewGuid()).ToArray();
        await using (var context = fixture.CreateContext())
        {
            context.BillingOrganizations.AddRange(additions.Select(id => new BillingOrganizationRecord { OrganizationId = id, BillingAccountId = account.Id }));
            await context.SaveChangesAsync();
        }
        var expected = additions.Append(account.AuthorityOrganizationId).ToHashSet();
        var seen = new HashSet<Guid>();
        Guid? cursor = null;
        var pageSizes = new List<int>();
        do
        {
            var page = await store.ListOrganizationsAsync(account.Id, cursor, CancellationToken.None);
            pageSizes.Add(page.OrganizationIds.Count);
            Assert.All(page.OrganizationIds, id => Assert.True(seen.Add(id)));
            if (page.NextCursor is { } next)
                Assert.Equal(page.OrganizationIds[^1], next);
            cursor = page.NextCursor;
        } while (cursor is not null);
        Assert.Equal(new[] { 20, 20, 5 }, pageSizes);
        Assert.True(expected.SetEquals(seen));
        Assert.DoesNotContain(other.AuthorityOrganizationId, seen);
        Assert.Empty((await store.ListOrganizationsAsync(Guid.NewGuid(), null, CancellationToken.None)).OrganizationIds);
        await Assert.ThrowsAsync<ArgumentException>(() => store.ListOrganizationsAsync(account.Id, Guid.Empty, CancellationToken.None));
    }
}
