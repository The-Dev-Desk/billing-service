using Billing.Application.Features.BillingAccounts;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

/// <summary>Persists payer and organization associations in SQL Server.</summary>
public sealed class BillingAccountStore : IBillingAccountStore
{
    private readonly IDbContextFactory<BillingDbContext> contexts;

    /// <summary>Creates a store using the Billing database context factory.</summary>
    /// <param name="contexts">The context factory.</param>
    public BillingAccountStore(IDbContextFactory<BillingDbContext> contexts)
    {
        this.contexts = contexts ?? throw new ArgumentNullException(nameof(contexts));
    }

    /// <inheritdoc />
    public async Task<BillingAccount?> GetOrCreateForAuthorityAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        RequireId(organizationId, nameof(organizationId));
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var existing = await FindByOrganizationAsync(context, organizationId, cancellationToken);
        if (existing is not null)
            return existing.AuthorityOrganizationId == organizationId ? existing : null;

        var accountId = Guid.NewGuid();
        context.BillingAccounts.Add(new BillingAccountRecord { Id = accountId, AuthorityOrganizationId = organizationId });
        context.BillingOrganizations.Add(new BillingOrganizationRecord { OrganizationId = organizationId, BillingAccountId = accountId });
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return new BillingAccount(accountId, organizationId);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
        {
            context.ChangeTracker.Clear();
            existing = await FindByOrganizationAsync(context, organizationId, cancellationToken);
            if (existing is null)
                throw new InvalidOperationException("The payer could not be resolved after a concurrent association conflict.", exception);
            return existing.AuthorityOrganizationId == organizationId ? existing : null;
        }
    }

    /// <inheritdoc />
    public async Task<BillingAccount?> FindAsync(Guid accountId, CancellationToken cancellationToken)
    {
        RequireId(accountId, nameof(accountId));
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        return await context.BillingAccounts.AsNoTracking().Where(account => account.Id == accountId)
            .Select(account => new BillingAccount(account.Id, account.AuthorityOrganizationId))
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<BillingAccount?> FindByOrganizationAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        RequireId(organizationId, nameof(organizationId));
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        return await FindByOrganizationAsync(context, organizationId, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> IsLinkedAsync(Guid accountId, Guid organizationId, CancellationToken cancellationToken)
    {
        RequireId(accountId, nameof(accountId));
        RequireId(organizationId, nameof(organizationId));
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        return await context.BillingOrganizations.AsNoTracking().AnyAsync(organization =>
            organization.OrganizationId == organizationId && organization.BillingAccountId == accountId, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<BillingOrganizationPage> ListOrganizationsAsync(Guid accountId, Guid? after, CancellationToken cancellationToken)
    {
        RequireId(accountId, nameof(accountId));
        if (after == Guid.Empty)
            throw new ArgumentException("The organization cursor cannot be empty.", nameof(after));
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var query = context.BillingOrganizations.AsNoTracking().Where(item => item.BillingAccountId == accountId);
        if (after is { } cursor)
            query = query.Where(item => item.OrganizationId.CompareTo(cursor) > 0);
        var rows = await query.OrderBy(item => item.OrganizationId).Select(item => item.OrganizationId).Take(21).ToArrayAsync(cancellationToken);
        var page = rows.Take(20).ToArray();
        return new BillingOrganizationPage(page, rows.Length > 20 ? page[^1] : null);
    }

    /// <inheritdoc />
    public async Task<OrganizationLinkResult> LinkAsync(Guid accountId, Guid organizationId, CancellationToken cancellationToken)
    {
        RequireId(accountId, nameof(accountId));
        RequireId(organizationId, nameof(organizationId));
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        context.BillingOrganizations.Add(new BillingOrganizationRecord { OrganizationId = organizationId, BillingAccountId = accountId });
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return OrganizationLinkResult.Linked;
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
        {
            context.ChangeTracker.Clear();
            var existing = await FindByOrganizationAsync(context, organizationId, cancellationToken);
            if (existing is null)
                throw new InvalidOperationException("The organization could not be resolved after a concurrent association conflict.", exception);
            return existing.Id == accountId ? OrganizationLinkResult.AlreadyLinked : OrganizationLinkResult.LinkedElsewhere;
        }
    }

    private static Task<BillingAccount?> FindByOrganizationAsync(BillingDbContext context, Guid organizationId,
        CancellationToken cancellationToken) =>
        (from organization in context.BillingOrganizations.AsNoTracking()
         join account in context.BillingAccounts.AsNoTracking() on organization.BillingAccountId equals account.Id
         where organization.OrganizationId == organizationId
         select new BillingAccount(account.Id, account.AuthorityOrganizationId)).SingleOrDefaultAsync(cancellationToken);

    private static void RequireId(Guid value, string name)
    {
        if (value == Guid.Empty)
            throw new ArgumentException("An identifier is required.", name);
    }
}
