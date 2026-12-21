using System.Text.Json;
using Billing.Application.Payments;
using Billing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises proposed seat assignments against SQL Server.</summary>
[Collection("BillingSql")]
public sealed class SeatAssignmentStoreTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates assignment tests using a migrated database.</summary>
    /// <param name="fixture">The SQL Server fixture.</param>
    public SeatAssignmentStoreTests(SqlFixture fixture) => this.fixture = fixture;

    /// <summary>Serializes concurrent assignments at the exact proposed capacity.</summary>
    [Fact]
    public async Task Assign_EnforcesCapacityAndIdempotencyUnderConcurrency()
    {
        var (account, organization, session) = await SeedAsync(2);
        var store = new SeatAssignmentStore(fixture.CreateContextFactory(), TimeProvider.System);
        var users = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();
        var results = await Task.WhenAll(users.Select(user => store.AssignAsync(account, session, organization, "reports", user, CancellationToken.None)));

        Assert.Equal(2, results.Count(result => result == SeatAssignmentResult.Assigned));
        Assert.Equal(6, results.Count(result => result == SeatAssignmentResult.CapacityReached));
        var assigned = users[Array.IndexOf(results, SeatAssignmentResult.Assigned)];
        Assert.Equal(SeatAssignmentResult.AlreadyAssigned, await store.AssignAsync(account, session, organization, "reports", assigned, CancellationToken.None));
        Assert.True(await store.RemoveAsync(account, session, organization, "reports", assigned, CancellationToken.None));
        Assert.True(await store.RemoveAsync(account, session, organization, "reports", assigned, CancellationToken.None));
        Assert.Equal(SeatAssignmentResult.Assigned, await store.AssignAsync(account, session, organization, "reports", users[Array.IndexOf(results, SeatAssignmentResult.CapacityReached)], CancellationToken.None));
    }

    /// <summary>Returns bounded cursor pages and isolates payers, organizations, and case-sensitive modules.</summary>
    [Fact]
    public async Task List_PaginatesAndRejectsUnavailableProposals()
    {
        var (account, organization, session) = await SeedAsync(25);
        var store = new SeatAssignmentStore(fixture.CreateContextFactory(), TimeProvider.System);
        var users = Enumerable.Range(0, 22).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var user in users)
            Assert.Equal(SeatAssignmentResult.Assigned, await store.AssignAsync(account, session, organization, "reports", user, CancellationToken.None));

        var first = await store.ListAsync(account, session, organization, "reports", null, CancellationToken.None);
        Assert.NotNull(first);
        Assert.Equal(20, first.UserIds.Count);
        Assert.NotNull(first.NextCursor);
        var second = await store.ListAsync(account, session, organization, "reports", first.NextCursor, CancellationToken.None);
        Assert.NotNull(second);
        Assert.Equal(2, second.UserIds.Count);
        Assert.Null(second.NextCursor);
        Assert.Equal(users.OrderBy(id => id), first.UserIds.Concat(second.UserIds).OrderBy(id => id));
        Assert.Null(await store.ListAsync(Guid.NewGuid(), session, organization, "reports", null, CancellationToken.None));
        Assert.Null(await store.ListAsync(account, session, Guid.NewGuid(), "reports", null, CancellationToken.None));
        Assert.Null(await store.ListAsync(account, session, organization, "Reports", null, CancellationToken.None));
        Assert.Equal(SeatAssignmentResult.Unavailable, await store.AssignAsync(account, session, organization, "Reports", Guid.NewGuid(), CancellationToken.None));
        Assert.False(await store.RemoveAsync(account, session, organization, "Reports", Guid.NewGuid(), CancellationToken.None));
    }

    /// <summary>Enforces the payer association for both referenced records in the database.</summary>
    [Fact]
    public async Task Assignments_RejectCrossPayerForeignKeys()
    {
        var (account, organization, session) = await SeedAsync(1);
        var (otherAccount, otherOrganization, otherSession) = await SeedAsync(1);
        await using var context = fixture.CreateContext();
        context.Set<SeatAssignmentRecord>().Add(new SeatAssignmentRecord
        {
            BillingAccountId = account, OrganizationId = otherOrganization, SessionReference = session,
            ModuleCode = "reports", UserId = Guid.NewGuid(), AssignedAt = DateTimeOffset.UtcNow
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();
        context.Set<SeatAssignmentRecord>().Add(new SeatAssignmentRecord
        {
            BillingAccountId = otherAccount, OrganizationId = otherOrganization, SessionReference = session,
            ModuleCode = "reports", UserId = Guid.NewGuid(), AssignedAt = DateTimeOffset.UtcNow
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.NotEqual(otherSession, session);
        Assert.NotEqual(organization, otherOrganization);
    }

    private async Task<(Guid Account, Guid Organization, string Session)> SeedAsync(int seats)
    {
        var account = Guid.NewGuid();
        var organization = Guid.NewGuid();
        var session = $"cs_test_{Guid.NewGuid():N}";
        var eventReference = $"evt_{Guid.NewGuid():N}";
        await using var context = fixture.CreateContext();
        context.BillingAccounts.Add(new BillingAccountRecord { Id = account, AuthorityOrganizationId = organization });
        context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
        {
            Reference = eventReference, EventType = "checkout.session.completed", Payload = "{}",
            OccurredAt = DateTimeOffset.UtcNow, ReceivedAt = DateTimeOffset.UtcNow,
            ProcessingState = "processed", ProcessedAt = DateTimeOffset.UtcNow
        });
        await context.SaveChangesAsync();
        context.BillingOrganizations.Add(new BillingOrganizationRecord { BillingAccountId = account, OrganizationId = organization });
        context.Set<CheckoutCompletionRecord>().Add(new CheckoutCompletionRecord
        {
            BillingAccountId = account, SessionReference = session, CustomerReference = $"cus_{Guid.NewGuid():N}",
            SubscriptionReference = $"sub_{Guid.NewGuid():N}", OperationId = Guid.NewGuid(), PaymentStatus = "unpaid",
            LastEventReference = eventReference, RefreshedAt = DateTimeOffset.UtcNow,
            RequestData = JsonSerializer.Serialize(new { version = 2, items = new[]
            {
                new { OrganizationId = organization, ModuleCode = "reports", Seats = seats, PriceReference = "price_reports" }
            } })
        });
        await context.SaveChangesAsync();
        return (account, organization, session);
    }
}
