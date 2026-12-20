using Billing.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Tests the SQL-enforced payer and organization invariants.</summary>
[Collection("BillingSql")]
public sealed class BillingDatabaseTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates database tests using the isolated SQL fixture.</summary>
    /// <param name="fixture">The migrated SQL Server fixture.</param>
    public BillingDatabaseTests(SqlFixture fixture)
    {
        this.fixture = fixture;
    }

    /// <summary>Allows multiple organizations on one payer but not multiple payers for an organization.</summary>
    [Fact]
    public async Task Organization_CanBelongToOnlyOneAccount()
    {
        var accountId = Guid.NewGuid();
        var otherAccountId = Guid.NewGuid();
        var organizationId = Guid.NewGuid();
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.AddRange(Account(accountId), Account(otherAccountId));
            context.BillingOrganizations.AddRange(
                new BillingOrganizationRecord { OrganizationId = organizationId, BillingAccountId = accountId },
                new BillingOrganizationRecord { OrganizationId = Guid.NewGuid(), BillingAccountId = accountId });
            await context.SaveChangesAsync();
        }

        await using var duplicate = fixture.CreateContext();
        duplicate.BillingOrganizations.Add(new BillingOrganizationRecord { OrganizationId = organizationId, BillingAccountId = otherAccountId });
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => duplicate.SaveChangesAsync());
        Assert.Contains(Assert.IsType<SqlException>(error.InnerException).Number, new[] { 2601, 2627 });
    }

    /// <summary>Enforces case-sensitive customer uniqueness and rejects padded references.</summary>
    [Fact]
    public async Task CustomerReferences_AreUniqueAndCaseSensitive()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var reference = $"cus_Aa{suffix}";
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.AddRange(
                Account(Guid.NewGuid(), reference),
                Account(Guid.NewGuid(), $"cus_aA{suffix}"));
            await context.SaveChangesAsync();
        }

        await using (var duplicate = fixture.CreateContext())
        {
            duplicate.BillingAccounts.Add(Account(Guid.NewGuid(), reference));
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => duplicate.SaveChangesAsync());
            Assert.Contains(Assert.IsType<SqlException>(error.InnerException).Number, new[] { 2601, 2627 });
        }

        await using var padded = fixture.CreateContext();
        padded.BillingAccounts.Add(Account(Guid.NewGuid(), reference + "x "));
        var paddedError = await Assert.ThrowsAsync<DbUpdateException>(() => padded.SaveChangesAsync());
        Assert.Equal(547, Assert.IsType<SqlException>(paddedError.InnerException).Number);
    }

    /// <summary>Rejects missing parent accounts and empty organization identifiers.</summary>
    [Fact]
    public async Task Organization_RequiresValidIdentifiersAndParent()
    {
        await using (var missingParent = fixture.CreateContext())
        {
            missingParent.BillingOrganizations.Add(new BillingOrganizationRecord { OrganizationId = Guid.NewGuid(), BillingAccountId = Guid.NewGuid() });
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => missingParent.SaveChangesAsync());
            Assert.Equal(547, Assert.IsType<SqlException>(error.InnerException).Number);
        }

        await using var emptyId = fixture.CreateContext();
        emptyId.BillingAccounts.Add(Account(Guid.Empty));
        var emptyError = await Assert.ThrowsAsync<DbUpdateException>(() => emptyId.SaveChangesAsync());
        Assert.Equal(547, Assert.IsType<SqlException>(emptyError.InnerException).Number);
    }

    /// <summary>Detects concurrent updates to the same payer.</summary>
    [Fact]
    public async Task Account_UsesOptimisticConcurrency()
    {
        var accountId = Guid.NewGuid();
        await using (var initial = fixture.CreateContext())
        {
            initial.BillingAccounts.Add(Account(accountId));
            await initial.SaveChangesAsync();
        }

        await using var first = fixture.CreateContext();
        await using var second = fixture.CreateContext();
        var firstCopy = await first.BillingAccounts.SingleAsync(account => account.Id == accountId);
        var secondCopy = await second.BillingAccounts.SingleAsync(account => account.Id == accountId);
        firstCopy.CustomerReference = $"cus_{Guid.NewGuid():N}";
        secondCopy.CustomerReference = $"cus_{Guid.NewGuid():N}";

        await first.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }

    private static BillingAccountRecord Account(Guid id, string? customerReference = null) => new()
    {
        Id = id,
        AuthorityOrganizationId = Guid.NewGuid(),
        CustomerReference = customerReference
    };
}
