using Billing.Application.Payments;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

/// <summary>Persists user assignments without treating a Checkout proposal as an entitlement.</summary>
public sealed class SeatAssignmentStore : ISeatAssignmentStore
{
    private readonly IDbContextFactory<BillingDbContext> contexts;
    private readonly TimeProvider clock;

    /// <summary>Creates a SQL-backed assignment store.</summary>
    /// <param name="contexts">The Billing database context factory.</param>
    /// <param name="clock">The assignment clock.</param>
    public SeatAssignmentStore(IDbContextFactory<BillingDbContext> contexts, TimeProvider clock)
    {
        this.contexts = contexts ?? throw new ArgumentNullException(nameof(contexts));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <inheritdoc />
    public async Task<SeatAssignmentResult> AssignAsync(Guid accountId, string sessionReference, Guid organizationId, string moduleCode, Guid userId, Guid membershipId,
        CancellationToken cancellationToken)
    {
        Validate(accountId, sessionReference, organizationId, moduleCode, userId);
        if (membershipId == Guid.Empty)
            throw new ArgumentException("A membership identifier is required.", nameof(membershipId));
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var completion = await LockCompletionAsync(context, accountId, sessionReference, cancellationToken);
        var capacity = await FindCapacityAsync(context, completion, accountId, organizationId, moduleCode, cancellationToken);
        if (capacity is null)
            return SeatAssignmentResult.Unavailable;

        var query = context.Set<SeatAssignmentRecord>().Where(item => item.SessionReference == sessionReference &&
            item.OrganizationId == organizationId && item.ModuleCode == moduleCode);
        var existing = await query.SingleOrDefaultAsync(item => item.UserId == userId, cancellationToken);
        if (existing is not null)
        {
            if (existing.MembershipId != membershipId)
            {
                existing.MembershipId = membershipId;
                existing.AssignedAt = clock.GetUtcNow();
                await context.SaveChangesAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return SeatAssignmentResult.AlreadyAssigned;
        }
        if (await query.CountAsync(cancellationToken) >= capacity.Value)
        {
            await transaction.CommitAsync(cancellationToken);
            return SeatAssignmentResult.CapacityReached;
        }
        context.Set<SeatAssignmentRecord>().Add(new SeatAssignmentRecord
        {
            BillingAccountId = accountId, SessionReference = sessionReference, OrganizationId = organizationId,
            ModuleCode = moduleCode, UserId = userId, MembershipId = membershipId, AssignedAt = clock.GetUtcNow()
        });
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return SeatAssignmentResult.Assigned;
    }

    /// <inheritdoc />
    public async Task<bool> RemoveAsync(Guid accountId, string sessionReference, Guid organizationId, string moduleCode, Guid userId,
        CancellationToken cancellationToken)
    {
        Validate(accountId, sessionReference, organizationId, moduleCode, userId);
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var completion = await LockCompletionAsync(context, accountId, sessionReference, cancellationToken);
        if (await FindCapacityAsync(context, completion, accountId, organizationId, moduleCode, cancellationToken) is null)
            return false;
        await context.Set<SeatAssignmentRecord>().Where(item => item.BillingAccountId == accountId && item.SessionReference == sessionReference &&
            item.OrganizationId == organizationId && item.ModuleCode == moduleCode && item.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <inheritdoc />
    public async Task<SeatAssignmentPage?> ListAsync(Guid accountId, string sessionReference, Guid organizationId, string moduleCode, Guid? after,
        CancellationToken cancellationToken)
    {
        var page = await ListBindingsAsync(accountId, sessionReference, organizationId, moduleCode, after, cancellationToken);
        return page is null ? null : new SeatAssignmentPage(page.Bindings.Select(item => item.UserId).ToArray(), page.NextCursor);
    }

    /// <inheritdoc />
    public async Task<SeatMembershipPage?> ListBindingsAsync(Guid accountId, string sessionReference, Guid organizationId, string moduleCode, Guid? after,
        CancellationToken cancellationToken)
    {
        Validate(accountId, sessionReference, organizationId, moduleCode, after);
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var completion = await context.Set<CheckoutCompletionRecord>().AsNoTracking().SingleOrDefaultAsync(item =>
            item.BillingAccountId == accountId && item.SessionReference == sessionReference, cancellationToken);
        if (await FindCapacityAsync(context, completion, accountId, organizationId, moduleCode, cancellationToken) is null)
            return null;
        var query = context.Set<SeatAssignmentRecord>().AsNoTracking().Where(item => item.BillingAccountId == accountId &&
            item.SessionReference == sessionReference && item.OrganizationId == organizationId && item.ModuleCode == moduleCode);
        if (after is { } cursor)
            query = query.Where(item => item.UserId.CompareTo(cursor) > 0);
        var rows = await query.OrderBy(item => item.UserId).Select(item => new SeatMembershipBinding(item.UserId, item.MembershipId, item.Version))
            .Take(21).ToArrayAsync(cancellationToken);
        var page = rows.Take(20).ToArray();
        return new SeatMembershipPage(page, rows.Length > 20 ? page[^1].UserId : null);
    }

    /// <inheritdoc />
    public async Task<int?> RemoveBindingsAsync(Guid accountId, string sessionReference, Guid organizationId, string moduleCode,
        IReadOnlyList<SeatMembershipBinding> bindings, CancellationToken cancellationToken)
    {
        Validate(accountId, sessionReference, organizationId, moduleCode, null);
        ArgumentNullException.ThrowIfNull(bindings);
        if (bindings.Count > 20 || bindings.Any(item => item is null || item.UserId == Guid.Empty || item.MembershipId == Guid.Empty ||
                item.Version is null || item.Version.Length != 8) ||
            bindings.Select(item => item.UserId).Distinct().Count() != bindings.Count)
            throw new ArgumentException("At most twenty distinct valid bindings are required.", nameof(bindings));
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var completion = await LockCompletionAsync(context, accountId, sessionReference, cancellationToken);
        if (await FindCapacityAsync(context, completion, accountId, organizationId, moduleCode, cancellationToken) is null)
            return null;
        var removed = 0;
        foreach (var binding in bindings)
            removed += await context.Set<SeatAssignmentRecord>().Where(item => item.BillingAccountId == accountId &&
                item.SessionReference == sessionReference && item.OrganizationId == organizationId && item.ModuleCode == moduleCode &&
                item.UserId == binding.UserId && item.MembershipId == binding.MembershipId && item.Version == binding.Version)
                .ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return removed;
    }

    private static Task<CheckoutCompletionRecord?> LockCompletionAsync(BillingDbContext context, Guid accountId, string sessionReference,
        CancellationToken cancellationToken) => context.Set<CheckoutCompletionRecord>()
        .FromSqlInterpolated($"SELECT * FROM [CheckoutCompletions] WITH (UPDLOCK, HOLDLOCK) WHERE [BillingAccountId] = {accountId} AND [SessionReference] = {sessionReference}")
        .SingleOrDefaultAsync(cancellationToken);

    private static async Task<int?> FindCapacityAsync(BillingDbContext context, CheckoutCompletionRecord? completion, Guid accountId,
        Guid organizationId, string moduleCode, CancellationToken cancellationToken)
    {
        if (completion is null || !await context.BillingOrganizations.AnyAsync(item => item.BillingAccountId == accountId &&
            item.OrganizationId == organizationId, cancellationToken))
            return null;
        var proposal = CheckoutProposalReader.Parse(accountId, completion.OperationId, completion.RequestData, true);
        return proposal.Items.SingleOrDefault(item => item.OrganizationId == organizationId &&
            string.Equals(item.ModuleCode, moduleCode, StringComparison.Ordinal))?.Seats;
    }

    private static void Validate(Guid accountId, string sessionReference, Guid organizationId, string moduleCode, Guid? userId)
    {
        if (accountId == Guid.Empty || organizationId == Guid.Empty || userId == Guid.Empty ||
            sessionReference is null || !ProviderCursor.IsValid(sessionReference, "cs_test_") ||
            moduleCode is null || !CheckoutCatalog.IsValidModuleCursor(moduleCode))
            throw new ArgumentException("Valid account, Checkout, organization, module, and user identifiers are required.");
    }
}
