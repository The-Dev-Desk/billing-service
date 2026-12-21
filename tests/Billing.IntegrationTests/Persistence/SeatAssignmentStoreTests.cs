using System.Text.Json;
using Billing.Application.Payments;
using Billing.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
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
        var results = await Task.WhenAll(users.Select(user => store.AssignAsync(account, session, organization, "reports", user, user, CancellationToken.None)));

        Assert.Equal(2, results.Count(result => result == SeatAssignmentResult.Assigned));
        Assert.Equal(6, results.Count(result => result == SeatAssignmentResult.CapacityReached));
        var assigned = users[Array.IndexOf(results, SeatAssignmentResult.Assigned)];
        Assert.Equal(SeatAssignmentResult.AlreadyAssigned, await store.AssignAsync(account, session, organization, "reports", assigned, assigned, CancellationToken.None));
        Assert.True(await store.RemoveAsync(account, session, organization, "reports", assigned, CancellationToken.None));
        Assert.True(await store.RemoveAsync(account, session, organization, "reports", assigned, CancellationToken.None));
        var waiting = users[Array.IndexOf(results, SeatAssignmentResult.CapacityReached)];
        Assert.Equal(SeatAssignmentResult.Assigned, await store.AssignAsync(account, session, organization, "reports", waiting, waiting, CancellationToken.None));
    }

    /// <summary>Rebinds a returning user only after an explicit authorized assignment request.</summary>
    [Fact]
    public async Task Assign_RebindsMembershipWithoutExceedingCapacity()
    {
        var (account, organization, session) = await SeedAsync(1);
        var store = new SeatAssignmentStore(fixture.CreateContextFactory(), TimeProvider.System);
        var user = Guid.NewGuid();
        var firstMembership = Guid.NewGuid();
        var newMembership = Guid.NewGuid();
        Assert.Equal(SeatAssignmentResult.Assigned,
            await store.AssignAsync(account, session, organization, "reports", user, firstMembership, CancellationToken.None));
        Assert.Equal(SeatAssignmentResult.AlreadyAssigned,
            await store.AssignAsync(account, session, organization, "reports", user, newMembership, CancellationToken.None));
        Assert.Equal(SeatAssignmentResult.CapacityReached,
            await store.AssignAsync(account, session, organization, "reports", Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None));
        await using var context = fixture.CreateContext();
        var record = await context.Set<SeatAssignmentRecord>().SingleAsync(item => item.SessionReference == session);
        Assert.Equal(user, record.UserId);
        Assert.Equal(newMembership, record.MembershipId);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.AssignAsync(account, session, organization, "reports", user, Guid.Empty, CancellationToken.None));
    }

    /// <summary>Fences cleanup against concurrent rebinding and deletion followed by recreation.</summary>
    [Fact]
    public async Task RemoveBindings_DoesNotRemoveChangedOrRecreatedAssignments()
    {
        var (account, organization, session) = await SeedAsync(2);
        var store = new SeatAssignmentStore(fixture.CreateContextFactory(), TimeProvider.System);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var firstMembership = Guid.NewGuid();
        var secondMembership = Guid.NewGuid();
        await store.AssignAsync(account, session, organization, "reports", first, firstMembership, CancellationToken.None);
        await store.AssignAsync(account, session, organization, "reports", second, secondMembership, CancellationToken.None);
        var snapshot = await store.ListBindingsAsync(account, session, organization, "reports", null, CancellationToken.None);
        Assert.NotNull(snapshot);
        Assert.Equal(2, snapshot.Bindings.Count);
        await store.AssignAsync(account, session, organization, "reports", first, Guid.NewGuid(), CancellationToken.None);
        await store.RemoveAsync(account, session, organization, "reports", second, CancellationToken.None);
        await store.AssignAsync(account, session, organization, "reports", second, secondMembership, CancellationToken.None);

        Assert.Equal(0, await store.RemoveBindingsAsync(account, session, organization, "reports", snapshot.Bindings, CancellationToken.None));
        var current = await store.ListBindingsAsync(account, session, organization, "reports", null, CancellationToken.None);
        Assert.NotNull(current);
        Assert.Equal(2, current.Bindings.Count);
        Assert.Equal(2, await store.RemoveBindingsAsync(account, session, organization, "reports", current.Bindings, CancellationToken.None));
        var empty = await store.ListAsync(account, session, organization, "reports", null, CancellationToken.None);
        Assert.NotNull(empty);
        Assert.Empty(empty.UserIds);
    }

    /// <summary>Returns bounded cursor pages and isolates payers, organizations, and case-sensitive modules.</summary>
    [Fact]
    public async Task List_PaginatesAndRejectsUnavailableProposals()
    {
        var (account, organization, session) = await SeedAsync(25);
        var store = new SeatAssignmentStore(fixture.CreateContextFactory(), TimeProvider.System);
        var users = Enumerable.Range(0, 22).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var user in users)
            Assert.Equal(SeatAssignmentResult.Assigned, await store.AssignAsync(account, session, organization, "reports", user, user, CancellationToken.None));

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
        Assert.Equal(SeatAssignmentResult.Unavailable, await store.AssignAsync(account, session, organization, "Reports", Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None));
        Assert.False(await store.RemoveAsync(account, session, organization, "Reports", Guid.NewGuid(), CancellationToken.None));
        var firstBindings = await store.ListBindingsAsync(account, session, organization, "reports", null, CancellationToken.None);
        Assert.NotNull(firstBindings);
        Assert.Equal(20, firstBindings.Bindings.Count);
        Assert.NotNull(firstBindings.NextCursor);
        Assert.Equal(20, await store.RemoveBindingsAsync(account, session, organization, "reports", firstBindings.Bindings, CancellationToken.None));
        var remainingBindings = await store.ListBindingsAsync(account, session, organization, "reports", firstBindings.NextCursor, CancellationToken.None);
        Assert.NotNull(remainingBindings);
        Assert.Equal(2, remainingBindings.Bindings.Count);
        Assert.Null(remainingBindings.NextCursor);
        Assert.Equal(2, await store.RemoveBindingsAsync(account, session, organization, "reports", remainingBindings.Bindings, CancellationToken.None));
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
            ModuleCode = "reports", UserId = Guid.NewGuid(), MembershipId = Guid.NewGuid(), AssignedAt = DateTimeOffset.UtcNow
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();
        context.Set<SeatAssignmentRecord>().Add(new SeatAssignmentRecord
        {
            BillingAccountId = otherAccount, OrganizationId = otherOrganization, SessionReference = session,
            ModuleCode = "reports", UserId = Guid.NewGuid(), MembershipId = Guid.NewGuid(), AssignedAt = DateTimeOffset.UtcNow
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.NotEqual(otherSession, session);
        Assert.NotEqual(organization, otherOrganization);
    }

    /// <summary>Enforces a nonempty Identity membership identifier at the database boundary.</summary>
    [Fact]
    public async Task Assignments_RejectEmptyMembershipId()
    {
        var (account, organization, session) = await SeedAsync(1);
        await using var context = fixture.CreateContext();
        context.Set<SeatAssignmentRecord>().Add(new SeatAssignmentRecord
        {
            BillingAccountId = account, OrganizationId = organization, SessionReference = session,
            ModuleCode = "reports", UserId = Guid.NewGuid(), MembershipId = Guid.Empty, AssignedAt = DateTimeOffset.UtcNow
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }

    /// <summary>Stops migration without deleting or inventing bindings for existing assignments.</summary>
    [Fact]
    public async Task MembershipMigration_RejectsExistingAssignmentsWithoutModifyingThem()
    {
        var connection = new SqlConnectionStringBuilder(fixture.ConnectionString)
        {
            InitialCatalog = $"BillingSeatMigration_{Guid.NewGuid():N}"
        }.ConnectionString;
        var options = new DbContextOptionsBuilder<BillingDbContext>().UseSqlServer(connection).Options;
        await using var context = new BillingDbContext(options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync("20261221060520_AddSeatAssignments");
        var (account, organization, session) = await SeedAsync(context, 1);
        var user = Guid.NewGuid();
        var assignedAt = DateTimeOffset.UtcNow;
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO [SeatAssignments] ([BillingAccountId], [SessionReference], [OrganizationId], [ModuleCode], [UserId], [AssignedAt])
            VALUES ({account}, {session}, {organization}, {"reports"}, {user}, {assignedAt})
            """);

        var error = await Assert.ThrowsAsync<SqlException>(() => migrator.MigrateAsync());
        Assert.Contains("Existing seat assignments require explicit resolution", error.Message, StringComparison.Ordinal);
        await context.Database.OpenConnectionAsync();
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT COUNT(*), COL_LENGTH('dbo.SeatAssignments', 'MembershipId') FROM dbo.SeatAssignments";
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(1, reader.GetInt32(0));
        Assert.True(reader.IsDBNull(1));
    }

    /// <summary>Adds row versions without discarding existing membership-bound assignments.</summary>
    [Fact]
    public async Task ReconciliationMigration_PreservesExistingBindings()
    {
        var connection = new SqlConnectionStringBuilder(fixture.ConnectionString)
        {
            InitialCatalog = $"BillingSeatVersion_{Guid.NewGuid():N}"
        }.ConnectionString;
        var options = new DbContextOptionsBuilder<BillingDbContext>().UseSqlServer(connection).Options;
        await using var context = new BillingDbContext(options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync("20261221081549_BindSeatMembership");
        var (account, organization, session) = await SeedAsync(context, 1);
        var user = Guid.NewGuid();
        var membership = Guid.NewGuid();
        var assignedAt = DateTimeOffset.UtcNow;
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO [SeatAssignments] ([BillingAccountId], [SessionReference], [OrganizationId], [ModuleCode], [UserId], [MembershipId], [AssignedAt])
            VALUES ({account}, {session}, {organization}, {"reports"}, {user}, {membership}, {assignedAt})
            """);
        await migrator.MigrateAsync();

        var row = await context.Set<SeatAssignmentRecord>().SingleAsync(item => item.SessionReference == session);
        Assert.Equal(user, row.UserId);
        Assert.Equal(membership, row.MembershipId);
        Assert.Equal(8, row.Version.Length);
    }

    private async Task<(Guid Account, Guid Organization, string Session)> SeedAsync(int seats)
    {
        await using var context = fixture.CreateContext();
        return await SeedAsync(context, seats);
    }

    private static async Task<(Guid Account, Guid Organization, string Session)> SeedAsync(BillingDbContext context, int seats)
    {
        var account = Guid.NewGuid();
        var organization = Guid.NewGuid();
        var session = $"cs_test_{Guid.NewGuid():N}";
        var eventReference = $"evt_{Guid.NewGuid():N}";
        context.BillingAccounts.Add(new BillingAccountRecord { Id = account, AuthorityOrganizationId = organization });
        await context.SaveChangesAsync();
        var now = DateTimeOffset.UtcNow;
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO [StripeWebhookEvents] ([Reference], [EventType], [Payload], [OccurredAt], [ReceivedAt], [ProcessingState], [ProcessedAt], [AttemptCount])
            VALUES ({eventReference}, {"checkout.session.completed"}, {"{}"}, {now}, {now}, {"processed"}, {now}, {0})
            """);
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
