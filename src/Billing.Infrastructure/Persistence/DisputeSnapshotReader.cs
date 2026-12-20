using Billing.Application.Payments;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

/// <summary>Reads bounded payer-scoped dispute snapshots from the Billing database.</summary>
public sealed class DisputeSnapshotReader : IDisputeSnapshotReader
{
    private const int PageSize = 25;
    private readonly IDbContextFactory<BillingDbContext> contexts;

    /// <summary>Creates a reader using the Billing database context factory.</summary>
    /// <param name="contexts">The database context factory.</param>
    public DisputeSnapshotReader(IDbContextFactory<BillingDbContext> contexts)
    {
        this.contexts = contexts ?? throw new ArgumentNullException(nameof(contexts));
    }

    /// <inheritdoc />
    public async Task<DisputePage> ListAsync(Guid accountId, string customerReference, string? startingAfter, CancellationToken cancellationToken)
    {
        if (accountId == Guid.Empty)
            throw new ArgumentException("A billing account identifier is required.", nameof(accountId));
        if (string.IsNullOrWhiteSpace(customerReference))
            throw new ArgumentException("A customer reference is required.", nameof(customerReference));
        if (!DisputeQueryService.IsValidCursor(startingAfter))
            throw new ArgumentException("The dispute cursor is invalid.", nameof(startingAfter));

        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var query = context.Set<DisputeSnapshotRecord>().AsNoTracking()
            .Where(item => item.BillingAccountId == accountId && item.CustomerReference == customerReference);
        if (startingAfter is not null)
            query = query.Where(item => string.Compare(item.Reference, startingAfter) > 0);
        var rows = await query.OrderBy(item => item.Reference).Take(PageSize + 1)
            .Select(item => new DisputeView(item.Reference, item.ChargeReference, item.PaymentIntentReference,
                item.Status, item.Currency, item.Amount, item.CreatedAt, item.EvidenceDueUnixSeconds, item.RefreshedAt))
            .ToArrayAsync(cancellationToken);
        var page = rows.Take(PageSize).ToArray();
        return new DisputePage(page, rows.Length > PageSize ? page[^1].Reference : null);
    }
}
